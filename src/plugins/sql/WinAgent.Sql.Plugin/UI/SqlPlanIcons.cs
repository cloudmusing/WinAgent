using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace WinAgent.Sql.Plugin
{
    /// <summary>算子图标类型（mssql 图标目录的矢量对应物——MapIconKey 按 camelCase 图标键映射，缺省 catch_all）。</summary>
    public enum SqlPlanOpIcon
    {
        Generic,
        TableScan, ClusteredIndexScan, IndexScan,
        ClusteredIndexSeek, IndexSeek,
        KeyLookup, RidLookup,
        NestedLoops, MergeJoin, HashJoin, AdaptiveJoin,
        HashAggregate, StreamAggregate, WindowAggregate,
        Filter, Sort, ComputeScalar, Top, Concat, Spool, ConstantScan,
        Parallelism, Assert, Segment, SequenceProject, Sequence, Bitmap,
        Insert, Update, Delete,
        TableValuedFunction, RemoteQuery, LogRowScan,
        // 2026-11-02 mssql 复刻补充件
        Result, CatchAll, ColumnstoreIndexScan, Split, MergeInterval, Rank, Print, TableMerge, RowCountSpool,
    }

    /// <summary>
    /// 算子图标绘制（30×30 视口）。SSMS 图标目录的简化矢量版：配色取 SSMS 惯例
    ///（扫描/查找=蓝箭头+页堆、聚合=Σ、连接=环形/汇入箭头），细节形状手绘近似——
    /// mssql 节点唯一身份标识就是图标（名字不进节点体），故这层是可读性的关键。
    /// </summary>
    internal static class SqlPlanIcons
    {
        // SSMS 惯例配色
        private static readonly Color ArrowBlue = Color.FromRgb(0x1F, 0x6F, 0xB2);
        private static readonly Color ArrowOrange = Color.FromRgb(0xE8, 0x8B, 0x0C);
        private static readonly Color PageBorder = Color.FromRgb(0x6E, 0x6E, 0x6E);
        private static readonly Color PageFill = Color.FromRgb(0xF4, 0xF4, 0xF4);
        private static readonly Color ClusterBar = Color.FromRgb(0xE8, 0x8B, 0x0C);
        private static readonly Color GlyphBlue = Color.FromRgb(0x1F, 0x6F, 0xB2);
        private static readonly Color GlyphGreen = Color.FromRgb(0x2E, 0x8B, 0x3A);
        private static readonly Color GlyphRed = Color.FromRgb(0xC6, 0x2F, 0x2F);
        private static readonly Color GlyphPurple = Color.FromRgb(0x7A, 0x5A, 0xC0);

        private static SolidColorBrush Br(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        // ── mssql 原版矢量渲染（executionPlanOperatorIcons.tsx 的 PNG 描摹路径数据，113 枚全量）──
        // 前景层=currentColor（随主题文本色），强调层=VS Code charts 色板（webview 同源色值）
        private static readonly Color ChartsBlue = Color.FromRgb(0x37, 0x94, 0xFF);
        private static readonly Color ChartsPurple = Color.FromRgb(0xB1, 0x80, 0xD7);
        private static readonly Color ChartsRed = Color.FromRgb(0xF1, 0x4C, 0x4C);
        private static readonly Color ChartsGreen = Color.FromRgb(0x89, 0xD1, 0x85);
        private static readonly Color ChartsYellow = Color.FromRgb(0xCC, 0xA7, 0x00);
        private static readonly Dictionary<string, List<Geometry>> DataGeoCache = new Dictionary<string, List<Geometry>>();

        /// <summary>按 mssql 图标键渲染原版矢量（30×30 视口，viewBox 缩放）；未命中返回 false。</summary>
        public static bool DrawData(DrawingContext dc, string iconKey)
        {
            SqlPlanIconData.IconEntry entry;
            if (!SqlPlanIconData.Entries.TryGetValue(SnakeKey(iconKey), out entry)) return false;
            List<Geometry> geos;
            lock (DataGeoCache)
            {
                if (!DataGeoCache.TryGetValue(SnakeKey(iconKey), out geos))
                {
                    geos = new List<Geometry>(entry.Layers.Length);
                    foreach (var layer in entry.Layers)
                    {
                        try
                        {
                            var g = Geometry.Parse(layer.Path);   // M/L/C 与 WPF 迷你语法兼容
                            g.Freeze();
                            geos.Add(g);
                        }
                        catch { geos.Add(null); }
                    }
                    DataGeoCache[SnakeKey(iconKey)] = geos;
                }
            }
            double scale = 30.0 / entry.ViewBox;
            dc.PushTransform(new ScaleTransform(scale, scale));
            for (int i = 0; i < entry.Layers.Length; i++)
            {
                if (geos[i] == null) continue;
                dc.DrawGeometry(AccentBrush(entry.Layers[i].Kind), null, geos[i]);
            }
            dc.Pop();
            return true;
        }

        private static SolidColorBrush AccentBrush(string kind)
        {
            if (kind == "blue") return Br(ChartsBlue);
            if (kind == "purple") return Br(ChartsPurple);
            if (kind == "red") return Br(ChartsRed);
            if (kind == "green") return Br(ChartsGreen);
            if (kind == "yellow") return Br(ChartsYellow);
            return SqlTheme.TextPrimary as SolidColorBrush ?? Brushes.Black;   // foreground=currentColor
        }
        private static Pen Pn(Color c, double w)
        {
            var p = new Pen(Br(c), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            p.Freeze();
            return p;
        }

        public static void Draw(DrawingContext dc, SqlPlanOpIcon icon)
        {
            switch (icon)
            {
                case SqlPlanOpIcon.TableScan: TableScan(dc); break;
                case SqlPlanOpIcon.ClusteredIndexScan: IndexStack(dc, true); ScanArrow(dc); break;
                case SqlPlanOpIcon.IndexScan: IndexStack(dc, false); ScanArrow(dc); break;
                case SqlPlanOpIcon.ClusteredIndexSeek: IndexStack(dc, true); SeekArrow(dc); break;
                case SqlPlanOpIcon.IndexSeek: IndexStack(dc, false); SeekArrow(dc); break;
                case SqlPlanOpIcon.KeyLookup: KeyGlyph(dc); LookupArrow(dc); break;
                case SqlPlanOpIcon.RidLookup: RidGlyph(dc); LookupArrow(dc); break;
                case SqlPlanOpIcon.NestedLoops: NestedLoops(dc); break;
                case SqlPlanOpIcon.MergeJoin: MergeJoin(dc); break;
                case SqlPlanOpIcon.HashJoin: HashBox(dc); TwoInputs(dc); break;
                case SqlPlanOpIcon.AdaptiveJoin: Adaptive(dc); break;
                case SqlPlanOpIcon.HashAggregate: Glyph(dc, "\u03A3", 9, 5, 16, GlyphBlue, true); HashDots(dc, 8, 18); break;
                case SqlPlanOpIcon.StreamAggregate: Glyph(dc, "\u03A3", 10, 4, 18, GlyphBlue, true); break;
                case SqlPlanOpIcon.WindowAggregate: WindowFrame(dc); Glyph(dc, "\u03A3", 9, 8, 13, GlyphBlue, true); break;
                case SqlPlanOpIcon.Filter: Funnel(dc); break;
                case SqlPlanOpIcon.Sort: SortBars(dc); break;
                case SqlPlanOpIcon.ComputeScalar: Glyph(dc, "\u0192x", 4, 7, 15, GlyphBlue, false, true); break;
                case SqlPlanOpIcon.Top: Glyph(dc, "T", 11, 3, 15, GlyphBlue, true); DownArrow(dc, 15, 19, 11, ArrowBlue); break;
                case SqlPlanOpIcon.Concat: Glyph(dc, "\u222A", 4, 4, 17, GlyphBlue, true); DownArrow(dc, 15, 20, 9, ArrowBlue); break;
                case SqlPlanOpIcon.Spool: Coil(dc); break;
                case SqlPlanOpIcon.ConstantScan: SinglePage(dc, 10, 8); LoopArrow(dc); break;
                case SqlPlanOpIcon.Parallelism: FanArrows(dc); break;
                case SqlPlanOpIcon.Assert: Shield(dc); Glyph(dc, "!", 13, 9, 12, GlyphRed, true); break;
                case SqlPlanOpIcon.Segment: Ruler(dc); break;
                case SqlPlanOpIcon.SequenceProject: Glyph(dc, "\u0192", 5, 4, 15, GlyphPurple, false, true); DownArrow(dc, 15, 20, 9, GlyphPurple); break;
                case SqlPlanOpIcon.Sequence: ThreeDown(dc); break;
                case SqlPlanOpIcon.Bitmap: BitmapGrid(dc); break;
                case SqlPlanOpIcon.Insert: Dml(dc, GlyphGreen, "\u2192"); break;
                case SqlPlanOpIcon.Update: Dml(dc, ArrowOrange, "\u270E"); break;
                case SqlPlanOpIcon.Delete: Dml(dc, GlyphRed, "\u2715"); break;
                case SqlPlanOpIcon.TableValuedFunction: TableBox(dc, 6, 9); Glyph(dc, "\u0192x", 5, 15, 10, GlyphPurple, false, true); break;
                case SqlPlanOpIcon.RemoteQuery: Globe(dc); break;
                case SqlPlanOpIcon.LogRowScan: SinglePage(dc, 12, 6); Wavy(dc); break;
                case SqlPlanOpIcon.Result: ResultRows(dc); break;
                case SqlPlanOpIcon.CatchAll: GenericBox(dc); break;
                case SqlPlanOpIcon.ColumnstoreIndexScan: ColumnstoreBars(dc); break;
                case SqlPlanOpIcon.Split: SplitArrows(dc); break;
                case SqlPlanOpIcon.MergeInterval: IntervalMerge(dc); break;
                case SqlPlanOpIcon.Rank: Podium(dc); break;
                case SqlPlanOpIcon.Print: Printer(dc); break;
                case SqlPlanOpIcon.TableMerge: MergeInto(dc); break;
                case SqlPlanOpIcon.RowCountSpool: Coil(dc); Glyph(dc, "#", 11, 11, 12, GlyphBlue, true); break;
                default: GenericBox(dc); break;
            }
        }

        /// <summary>
        /// mssql 图标键（Operation.Image，camelCase）→ 枚举（executionPlanOperatorIcons：别名表→camelCase 转
        /// snake_case→命中图标名，缺省 iterator_catch_all）。
        /// </summary>
        /// <summary>camelCase 图标键 → snake 规范键（mssql operatorTypeAliases 原表 + ([a-z0-9])([A-Z]) 拆词）。</summary>
        public static string SnakeKey(string iconKey)
        {
            var key = iconKey ?? "";
            switch (key)
            {
                // mssql operatorTypeAliases 原表
                case "switchStatement": key = "switch"; break;
                case "tfp": key = "predict"; break;
                case "windowSpool": key = "table_spool"; break;
                case "populateQuery": key = "population_query"; break;
                case "deleteOperator": key = "delete"; break;
                case "ifOperator": key = "if"; break;
                case "tsql": key = "sql"; break;
                case "keyLookup": key = "bookmark_lookup"; break;
                case "groupByApply": key = "apply"; break;
                case "localCube": key = "intrinsic"; break;
            }
            // camelCase → snake_case（正则 ([a-z0-9])([A-Z]) → $1_$2 小写）
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < key.Length; i++)
            {
                var c = key[i];
                if (i > 0 && char.IsUpper(c) && (char.IsLower(key[i - 1]) || char.IsDigit(key[i - 1]))) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        public static SqlPlanOpIcon MapIconKey(string iconKey)
        {
            switch (SnakeKey(iconKey))
            {
                case "table_scan": return SqlPlanOpIcon.TableScan;
                case "clustered_index_scan": return SqlPlanOpIcon.ClusteredIndexScan;
                case "index_scan": return SqlPlanOpIcon.IndexScan;
                case "columnstore_index_scan": return SqlPlanOpIcon.ColumnstoreIndexScan;
                case "clustered_index_seek": return SqlPlanOpIcon.ClusteredIndexSeek;
                case "index_seek": return SqlPlanOpIcon.IndexSeek;
                case "key_lookup":
                case "bookmark_lookup": return SqlPlanOpIcon.KeyLookup;
                case "rid_lookup": return SqlPlanOpIcon.RidLookup;
                case "nested_loops": return SqlPlanOpIcon.NestedLoops;
                case "merge_join": return SqlPlanOpIcon.MergeJoin;
                case "hash_match":
                case "hash_match_root":
                case "hash_match_team": return SqlPlanOpIcon.HashJoin;
                case "adaptive_join": return SqlPlanOpIcon.AdaptiveJoin;
                case "stream_aggregate": return SqlPlanOpIcon.StreamAggregate;
                case "aggregate":
                case "group_by_aggregate": return SqlPlanOpIcon.HashAggregate;
                case "window_aggregate": return SqlPlanOpIcon.WindowAggregate;
                case "filter": return SqlPlanOpIcon.Filter;
                case "sort": return SqlPlanOpIcon.Sort;
                case "compute_scalar": return SqlPlanOpIcon.ComputeScalar;
                case "top": return SqlPlanOpIcon.Top;
                case "concatenation": return SqlPlanOpIcon.Concat;
                case "spool":
                case "table_spool":
                case "index_spool": return SqlPlanOpIcon.Spool;
                case "row_count_spool": return SqlPlanOpIcon.RowCountSpool;
                case "constant_scan": return SqlPlanOpIcon.ConstantScan;
                case "parallelism":
                case "parallelism_distribute":
                case "parallelism_repartition": return SqlPlanOpIcon.Parallelism;
                case "assert": return SqlPlanOpIcon.Assert;
                case "segment": return SqlPlanOpIcon.Segment;
                case "sequence_project": return SqlPlanOpIcon.SequenceProject;
                case "sequence": return SqlPlanOpIcon.Sequence;
                case "bitmap": return SqlPlanOpIcon.Bitmap;
                case "insert":
                case "clustered_index_insert":
                case "index_insert":
                case "table_insert": return SqlPlanOpIcon.Insert;
                case "update":
                case "clustered_index_update":
                case "index_update":
                case "table_update": return SqlPlanOpIcon.Update;
                case "delete":
                case "clustered_index_delete":
                case "index_delete":
                case "table_delete": return SqlPlanOpIcon.Delete;
                case "table_merge": return SqlPlanOpIcon.TableMerge;
                case "split": return SqlPlanOpIcon.Split;
                case "merge_interval": return SqlPlanOpIcon.MergeInterval;
                case "rank": return SqlPlanOpIcon.Rank;
                case "print": return SqlPlanOpIcon.Print;
                case "table_valued_function": return SqlPlanOpIcon.TableValuedFunction;
                case "remote_query":
                case "remote_scan":
                case "remote_index_scan":
                case "remote_index_seek": return SqlPlanOpIcon.RemoteQuery;
                case "log_row_scan": return SqlPlanOpIcon.LogRowScan;
                case "result": return SqlPlanOpIcon.Result;
                case "clustered_update":
                case "columnstore_index_delete":
                case "columnstore_index_insert":
                case "columnstore_index_merge":
                case "columnstore_index_update": return SqlPlanOpIcon.Update;
                case "apply":
                case "group_by_apply": return SqlPlanOpIcon.NestedLoops;
                default: return SqlPlanOpIcon.CatchAll;
            }
        }

        // ── 通用件 ──

        private static void Glyph(DrawingContext dc, string text, double x, double y, double size, Color color, bool bold, bool italic = false)
        {
            var tf = new Typeface(new FontFamily("Segoe UI"), italic ? FontStyles.Italic : FontStyles.Normal,
                bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, size, Br(color));
            dc.DrawText(ft, new Point(x, y));
        }

        private static void Poly(DrawingContext dc, Brush fill, Pen pen, params Point[] pts)
        {
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                ctx.BeginFigure(pts[0], true, true);
                for (int i = 1; i < pts.Length; i++) ctx.LineTo(pts[i], true, true);
            }
            sg.Freeze();
            dc.DrawGeometry(fill, pen, sg);
        }

        private static void Arc(DrawingContext dc, Pen pen, Point from, Point to, double rx, double ry)
        {
            var fig = new PathFigure { StartPoint = from };
            fig.Segments.Add(new ArcSegment(to, new Size(rx, ry), 0, false, SweepDirection.Clockwise, true));
            var geo = new PathGeometry(new[] { fig });
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }

        private static void SolidArrow(DrawingContext dc, double x1, double y1, double x2, double y2, Color color, double thickness)
        {
            dc.DrawLine(Pn(color, thickness), new Point(x1, y1), new Point(x2, y2));
            ArrowHead(dc, x1, y1, x2, y2, color, thickness + 2.2);
        }

        private static void ArrowHead(DrawingContext dc, double x1, double y1, double x2, double y2, Color color, double size)
        {
            var ang = Math.Atan2(y2 - y1, x2 - x1);
            var a = ang - 0.45;
            var b = ang + 0.45;
            var s = Br(color);
            Poly(dc, s, null, new Point(x2, y2),
                new Point(x2 - size * Math.Cos(a), y2 - size * Math.Sin(a)),
                new Point(x2 - size * Math.Cos(b), y2 - size * Math.Sin(b)));
        }

        private static void DownArrow(DrawingContext dc, double cx, double y, double len, Color color)
        {
            SolidArrow(dc, cx, y, cx, y + len, color, 1.8);
        }

        // ── 页堆（索引）/表 ──

        private static void IndexStack(DrawingContext dc, bool clustered)
        {
            for (int i = 0; i < 3; i++)
            {
                var y = 13 - i * 4;
                var r = new Rect(6, y, 17, 6.5);
                dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1), r);
                if (clustered && i == 0)
                    dc.DrawRectangle(Br(ClusterBar), null, new Rect(7, y + 4.6, 15, 1.9));
                else
                    dc.DrawLine(Pn(PageBorder, 0.7), new Point(8.5, y + 3.2), new Point(20, y + 3.2));
            }
        }

        private static void SinglePage(DrawingContext dc, double x, double y)
        {
            var r = new Rect(x, y, 13, 16);
            dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1), r);
            for (int i = 1; i <= 3; i++)
                dc.DrawLine(Pn(PageBorder, 0.7), new Point(x + 2, y + 3.5 * i), new Point(x + 11, y + 3.5 * i));
        }

        private static void TableBox(DrawingContext dc, double x, double y)
        {
            var r = new Rect(x, y, 18, 13);
            dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1), r);
            dc.DrawLine(Pn(PageBorder, 0.8), new Point(x, y + 5), new Point(x + 18, y + 5));
            dc.DrawLine(Pn(PageBorder, 0.8), new Point(x + 9, y + 5), new Point(x + 9, y + 13));
        }

        private static void TableScan(DrawingContext dc)
        {
            TableBox(dc, 6, 13);
            ScanArrow(dc);
        }

        private static void ScanArrow(DrawingContext dc)
        {
            var pen = Pn(ArrowBlue, 2);
            var fig = new PathFigure { StartPoint = new Point(3, 11) };
            fig.Segments.Add(new QuadraticBezierSegment(new Point(12, 1), new Point(25, 8), true));
            var geo = new PathGeometry(new[] { fig });
            dc.DrawGeometry(null, pen, geo);
            ArrowHead(dc, 17, 3.5, 25, 8, ArrowBlue, 4.6);
        }

        private static void SeekArrow(DrawingContext dc)
        {
            SolidArrow(dc, 25, 4, 15, 14, ArrowBlue, 2);
            // 放大镜（SEEK 的身份记号）
            var lens = new EllipseGeometry(new Point(21.5, 20), 3.8, 3.8);
            dc.DrawGeometry(null, Pn(ArrowBlue, 1.4), lens);
            dc.DrawLine(Pn(ArrowBlue, 1.4), new Point(19, 22.5), new Point(16, 25.5));
        }

        // ── 查找 ──

        private static void KeyGlyph(DrawingContext dc)
        {
            var c = new EllipseGeometry(new Point(9, 9), 3.5, 3.5);
            dc.DrawGeometry(null, Pn(ArrowOrange, 1.6), c);
            dc.DrawLine(Pn(ArrowOrange, 1.6), new Point(11.5, 11.5), new Point(15, 15));
            dc.DrawLine(Pn(ArrowOrange, 1.6), new Point(13, 13), new Point(16, 10));
        }

        private static void RidGlyph(DrawingContext dc)
        {
            var r = new Rect(5, 4, 8, 11);
            dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1), r);
            dc.DrawLine(Pn(PageBorder, 0.8), new Point(7, 8), new Point(11, 8));
            dc.DrawLine(Pn(PageBorder, 0.8), new Point(7, 11), new Point(11, 11));
        }

        private static void LookupArrow(DrawingContext dc)
        {
            var pen = Pn(ArrowBlue, 1.8);
            var fig = new PathFigure { StartPoint = new Point(25, 6) };
            fig.Segments.Add(new QuadraticBezierSegment(new Point(24, 20), new Point(13, 25), true));
            dc.DrawGeometry(null, pen, new PathGeometry(new[] { fig }));
            ArrowHead(dc, 19, 24.4, 13, 25, ArrowBlue, 4.2);
        }

        // ── 连接 ──

        private static void NestedLoops(DrawingContext dc)
        {
            var pen = Pn(ArrowBlue, 1.6);
            var c1 = new EllipseGeometry(new Point(9, 10), 5.5, 5.5);
            var c2 = new EllipseGeometry(new Point(21, 20), 5.5, 5.5);
            dc.DrawGeometry(null, pen, c1);
            dc.DrawGeometry(null, pen, c2);
            // 环内小箭头（循环）
            Arc(dc, pen, new Point(9, 6.5), new Point(12, 9), 4, 4);
            Arc(dc, pen, new Point(21, 16.5), new Point(24, 19), 4, 4);
        }

        private static void MergeJoin(DrawingContext dc)
        {
            SolidArrow(dc, 2, 9, 12, 14, ArrowBlue, 1.8);
            SolidArrow(dc, 2, 21, 12, 16, ArrowBlue, 1.8);
            SolidArrow(dc, 14, 15, 27, 15, GlyphPurple, 2);
        }

        private static void HashBox(DrawingContext dc)
        {
            var r = new Rect(12, 8, 14, 14);
            dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1), r);
            var pen = Pn(ArrowOrange, 1.4);
            dc.DrawLine(pen, new Point(15, 12), new Point(23, 12));
            dc.DrawLine(pen, new Point(15, 15), new Point(23, 15));
            dc.DrawLine(pen, new Point(15, 18), new Point(23, 18));
            dc.DrawLine(pen, new Point(19, 10), new Point(19, 20));
        }

        private static void HashDots(DrawingContext dc, double x, double y)
        {
            var b = Br(ArrowOrange);
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    dc.DrawEllipse(b, null, new Point(x + 2 + i * 5, y + 2 + j * 4), 1.4, 1.4);
        }

        private static void TwoInputs(DrawingContext dc)
        {
            SolidArrow(dc, 1, 9, 10, 12, ArrowBlue, 1.7);
            SolidArrow(dc, 1, 21, 10, 17, ArrowBlue, 1.7);
        }

        private static void Adaptive(DrawingContext dc)
        {
            var r = new Rect(4, 8, 22, 14);
            dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1), r);
            var pen = Pn(GlyphPurple, 1.2);
            dc.DrawLine(pen, new Point(15, 8), new Point(15, 22));
            Glyph(dc, "\u29EB", 5, 10, 10, ArrowOrange, false);   // ⧫ 网格（哈什半）
            var c = new EllipseGeometry(new Point(22.5, 15), 3.2, 3.2);
            dc.DrawGeometry(null, Pn(ArrowBlue, 1.2), c);          // 环半（嵌套半）
        }

        // ── 其它 ──

        private static void Funnel(DrawingContext dc)
        {
            Poly(dc, Br(Color.FromRgb(0xD9, 0xE8, 0xF5)), Pn(ArrowBlue, 1.4),
                new Point(4, 7), new Point(26, 7), new Point(17, 17), new Point(17, 25), new Point(13, 25), new Point(13, 17));
        }

        private static void SortBars(DrawingContext dc)
        {
            var b = Br(ArrowBlue);
            dc.DrawRectangle(b, null, new Rect(5, 6, 20, 4));
            dc.DrawRectangle(b, null, new Rect(5, 12, 13, 4));
            dc.DrawRectangle(b, null, new Rect(5, 18, 7, 4));
        }

        private static void Coil(DrawingContext dc)
        {
            var pen = Pn(GlyphPurple, 1.8);
            Arc(dc, pen, new Point(6, 8), new Point(24, 8), 9, 9);
            Arc(dc, pen, new Point(8, 15), new Point(22, 15), 7, 7);
            Arc(dc, pen, new Point(10, 21), new Point(20, 21), 5, 5);
        }

        private static void LoopArrow(DrawingContext dc)
        {
            var pen = Pn(ArrowBlue, 1.5);
            var fig = new PathFigure { StartPoint = new Point(26, 20) };
            fig.Segments.Add(new QuadraticBezierSegment(new Point(24, 28), new Point(8, 24), true));
            dc.DrawGeometry(null, pen, new PathGeometry(new[] { fig }));
            ArrowHead(dc, 14, 26.6, 8, 24, ArrowBlue, 3.8);
        }

        private static void FanArrows(DrawingContext dc)
        {
            SolidArrow(dc, 4, 15, 26, 5, ArrowBlue, 1.8);
            SolidArrow(dc, 4, 15, 26, 15, ArrowBlue, 1.8);
            SolidArrow(dc, 4, 15, 26, 25, ArrowBlue, 1.8);
        }

        private static void Shield(DrawingContext dc)
        {
            var fig = new PathFigure { StartPoint = new Point(15, 3) };
            fig.Segments.Add(new LineSegment(new Point(26, 7), true));
            fig.Segments.Add(new LineSegment(new Point(25, 18), true));
            fig.Segments.Add(new QuadraticBezierSegment(new Point(21, 26), new Point(15, 28), true));
            fig.Segments.Add(new QuadraticBezierSegment(new Point(9, 26), new Point(5, 18), true));
            fig.Segments.Add(new LineSegment(new Point(4, 7), true));
            fig.Segments.Add(new LineSegment(new Point(15, 3), true));
            var geo = new PathGeometry(new[] { fig });
            dc.DrawGeometry(Br(PageFill), Pn(PageBorder, 1.2), geo);
        }

        private static void Ruler(DrawingContext dc)
        {
            dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1.2), new Rect(5, 10, 20, 10));
            for (int i = 0; i < 5; i++)
                dc.DrawLine(Pn(PageBorder, 1), new Point(9 + i * 3.5, 10), new Point(9 + i * 3.5, i % 2 == 0 ? 14 : 12.5));
        }

        private static void ThreeDown(DrawingContext dc)
        {
            DownArrow(dc, 8, 4, 9, ArrowBlue);
            DownArrow(dc, 15, 4, 9, ArrowBlue);
            DownArrow(dc, 22, 4, 9, ArrowBlue);
        }

        private static void BitmapGrid(DrawingContext dc)
        {
            var pen = Pn(ArrowBlue, 1.2);
            dc.DrawRectangle(null, pen, new Rect(5, 8, 18, 14));
            dc.DrawLine(pen, new Point(5, 15), new Point(23, 15));
            dc.DrawLine(pen, new Point(14, 8), new Point(14, 22));
            dc.DrawRectangle(Br(ArrowBlue), null, new Rect(14, 8, 9, 7));
        }

        private static void Dml(DrawingContext dc, Color color, string mark)
        {
            TableBox(dc, 3, 3);
            Glyph(dc, mark, 5, 14, 15, color, true);
        }

        private static void Globe(DrawingContext dc)
        {
            var pen = Pn(GlyphBlue, 1.4);
            var g = new EllipseGeometry(new Point(15, 15), 10, 10);
            dc.DrawGeometry(null, pen, g);
            dc.DrawLine(pen, new Point(5, 15), new Point(25, 15));
            var fig = new PathFigure { StartPoint = new Point(8, 8) };
            fig.Segments.Add(new QuadraticBezierSegment(new Point(15, 12), new Point(22, 8), true));
            var f2 = new PathFigure { StartPoint = new Point(8, 22) };
            f2.Segments.Add(new QuadraticBezierSegment(new Point(15, 18), new Point(22, 22), true));
            dc.DrawGeometry(null, pen, new PathGeometry(new[] { fig, f2 }));
        }

        private static void Wavy(DrawingContext dc)
        {
            var pen = Pn(ArrowBlue, 1.6);
            var fig = new PathFigure { StartPoint = new Point(3, 24) };
            fig.Segments.Add(new QuadraticBezierSegment(new Point(8, 18), new Point(13, 24), true));
            fig.Segments.Add(new QuadraticBezierSegment(new Point(18, 30), new Point(23, 23), true));
            dc.DrawGeometry(null, pen, new PathGeometry(new[] { fig }));
            ArrowHead(dc, 19, 25, 23, 23, ArrowBlue, 3.6);
        }

        private static void WindowFrame(DrawingContext dc)
        {
            dc.DrawRectangle(null, Pn(PageBorder, 1.2), new Rect(4, 4, 22, 22));
            dc.DrawLine(Pn(PageBorder, 1), new Point(4, 8), new Point(26, 8));
        }

        // ── 2026-11-02 mssql 复刻补充件 ──

        private static void ResultRows(DrawingContext dc)
        {
            // result.png：结果集页+三行数据+底缘粗条
            dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1.2), new Rect(5, 4, 20, 22));
            dc.DrawLine(Pn(PageBorder, 1), new Point(5, 9), new Point(25, 9));
            for (int i = 0; i < 3; i++)
                dc.DrawLine(Pn(GlyphBlue, 1.4), new Point(8, 13 + i * 4.5), new Point(22, 13 + i * 4.5));
            dc.DrawRectangle(Br(ArrowBlue), null, new Rect(5, 24, 20, 2));
        }

        private static void ColumnstoreBars(DrawingContext dc)
        {
            // columnstore_index_scan.png：三段列存储柱+扫描箭头
            dc.DrawRectangle(Br(GlyphBlue), null, new Rect(5, 8, 4, 16));
            dc.DrawRectangle(Br(GlyphBlue), null, new Rect(11, 12, 4, 12));
            dc.DrawRectangle(Br(GlyphBlue), null, new Rect(17, 6, 4, 18));
            SolidArrow(dc, 4, 5, 26, 2, ArrowOrange, 1.6);
        }

        private static void SplitArrows(DrawingContext dc)
        {
            SolidArrow(dc, 3, 15, 13, 15, ArrowBlue, 1.8);
            SolidArrow(dc, 13, 15, 27, 6, ArrowBlue, 1.8);
            SolidArrow(dc, 13, 15, 27, 24, ArrowBlue, 1.8);
        }

        private static void IntervalMerge(DrawingContext dc)
        {
            dc.DrawRectangle(Br(PageFill), Pn(GlyphBlue, 1.3), new Rect(3, 6, 10, 5));
            dc.DrawRectangle(Br(PageFill), Pn(GlyphBlue, 1.3), new Rect(9, 13, 12, 5));
            SolidArrow(dc, 3, 8, 15, 15, ArrowBlue, 1.5);
            SolidArrow(dc, 19, 15, 27, 22, ArrowBlue, 1.5);
        }

        private static void Podium(DrawingContext dc)
        {
            dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1.2), new Rect(10, 10, 10, 14));
            dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1.2), new Rect(2, 15, 8, 9));
            dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1.2), new Rect(20, 18, 8, 6));
            dc.DrawRectangle(Br(ArrowOrange), null, new Rect(10, 10, 10, 3));
        }


        private static void Printer(DrawingContext dc)
        {
            dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1.2), new Rect(9, 4, 12, 7));
            dc.DrawRectangle(Br(PageFill), Pn(GlyphBlue, 1.4), new Rect(4, 11, 22, 10));
            dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1.1), new Rect(9, 18, 12, 8));
            dc.DrawLine(Pn(GlyphBlue, 1.2), new Point(21, 13), new Point(24, 13));
        }

        private static void MergeInto(DrawingContext dc)
        {
            TableBox(dc, 17, 3);
            SolidArrow(dc, 3, 8, 14, 13, ArrowBlue, 1.7);
            SolidArrow(dc, 3, 24, 14, 17, ArrowBlue, 1.7);
        }

        private static void GenericBox(DrawingContext dc)
        {
            dc.DrawRectangle(Br(PageFill), Pn(PageBorder, 1.2), new Rect(6, 6, 18, 18));
            Glyph(dc, "?", 12, 9, 13, Color.FromRgb(0x88, 0x88, 0x88), true);
        }
    }

    /// <summary>图标宿主元素（30×30，OnRender 直绘——AffectsRender 随 Icon 属性切换重画）。</summary>
    public sealed class SqlPlanIconElement : FrameworkElement
    {
        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
            "Icon", typeof(SqlPlanOpIcon), typeof(SqlPlanIconElement),
            new FrameworkPropertyMetadata(SqlPlanOpIcon.Generic, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty IconKeyProperty = DependencyProperty.Register(
            "IconKey", typeof(string), typeof(SqlPlanIconElement),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

        public SqlPlanOpIcon Icon
        {
            get { return (SqlPlanOpIcon)GetValue(IconProperty); }
            set { SetValue(IconProperty, value); }
        }

        /// <summary>mssql 图标键（camelCase）——命中 SqlPlanIconData 时按原版矢量渲染（与 mssql 一模一样）。</summary>
        public string IconKey
        {
            get { return (string)GetValue(IconKeyProperty); }
            set { SetValue(IconKeyProperty, value); }
        }

        public SqlPlanIconElement() { Width = 30; Height = 30; }

        protected override void OnRender(DrawingContext dc)
        {
            // 数据优先（mssql 原版 PNG 描摹矢量）；键未命中回退手绘枚举版
            if (IconKey != null && IconKey.Length > 0 && SqlPlanIcons.DrawData(dc, IconKey)) return;
            SqlPlanIcons.Draw(dc, Icon);
        }
    }
}
