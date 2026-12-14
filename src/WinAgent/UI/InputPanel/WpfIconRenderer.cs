using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SD = System.Drawing;

namespace WinAgent.UI
{
    internal static class WpfIconRenderer
    {
        public static SD.Bitmap Render(
            string pathData,
            SD.Color stroke,
            double strokeThickness,
            Size viewSize,
            int pixelSize,
            SD.Color? fill = null,
            SD.Color? wpsBackground = null)
        {
            return RenderCore(pathData, stroke, strokeThickness, viewSize, pixelSize, fill, true, wpsBackground, transparent: false);
        }

        // transparent: 为自绘 plate 的 WinForms 控件（如 SendButton：圆角蓝底是 g.FillPath 自绘的）
        // 提供——这类控件的 glyph 必须画在透明位图上叠加 plate，绝不能再由 WPF 铺一层不透明底
        // （否则 WPS 下会看到一块方方正正的灰/白底盖住圆角 plate）。Ribbon 图标不需要此开关。
        public static SD.Bitmap RenderExact(
            string pathData,
            SD.Color stroke,
            double strokeThickness,
            Size viewSize,
            int pixelSize,
            SD.Color? fill = null,
            SD.Color? wpsBackground = null,
            bool transparent = false)
        {
            return RenderCore(pathData, stroke, strokeThickness, viewSize, pixelSize, fill, false, wpsBackground, transparent);
        }

        private static SD.Bitmap RenderCore(
            string pathData,
            SD.Color stroke,
            double strokeThickness,
            Size viewSize,
            int pixelSize,
            SD.Color? fill,
            bool supersample,
            SD.Color? wpsBackground,
            bool transparent)
        {
            // 4x 超采样（2026-10-02）：1px 级细线在 2x+bicubic 下采样后边缘半透明像素多、观感发虚；
            // 4x 收敛明显更好。图标位图带缓存，成本可忽略。
            int renderSize = supersample ? pixelSize * 4 : pixelSize;

            var strokeBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(
                stroke.A, stroke.R, stroke.G, stroke.B));
            strokeBrush.Freeze();

            var geometry = PathGeometry.CreateFromGeometry(StreamGeometry.Parse(pathData));
            var bounds = geometry.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
                bounds = new Rect(0, 0, viewSize.Width, viewSize.Height);

            double viewportScaleX = renderSize / viewSize.Width;
            double viewportScaleY = renderSize / viewSize.Height;
            double baseScale = Math.Min(viewportScaleX, viewportScaleY);

            var transform = new TransformGroup();
            // 线宽用「字形实际缩放比」而非画布比例（2026-10-02 修正）：supersample 分支几何体
            // 按内容 bounds 放大到 82% 填充（如盾牌 16x19 → scale≈1.8x > 画布比 1.75x），pen 若
            // 仍用画布比例会导致「字放大、线没放大」，图标越大线越显细、观感发虚。
            double contentScale;
            if (supersample)
            {
                const double fillRatio = 0.82;
                double contentSize = renderSize * fillRatio;
                double maxDim = Math.Max(bounds.Width, bounds.Height);
                double scale = contentSize / maxDim;
                double offsetX = (renderSize - bounds.Width * scale) / 2 - bounds.X * scale;
                double offsetY = (renderSize - bounds.Height * scale) / 2 - bounds.Y * scale;
                contentScale = scale;
                transform.Children.Add(new ScaleTransform(scale, scale));
                transform.Children.Add(new TranslateTransform(offsetX, offsetY));
            }
            else
            {
                contentScale = baseScale;
                double offsetX = (renderSize - viewSize.Width * viewportScaleX) / 2.0;
                double offsetY = (renderSize - viewSize.Height * viewportScaleY) / 2.0;
                transform.Children.Add(new ScaleTransform(viewportScaleX, viewportScaleY));
                transform.Children.Add(new TranslateTransform(offsetX, offsetY));
            }
            transform.Freeze();

            var pen = new Pen(strokeBrush, strokeThickness * contentScale)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            pen.Freeze();

            var transformedGeometry = geometry.Clone();
            transformedGeometry.Transform = transform;
            transformedGeometry.Freeze();

            Brush fillBrush = null;
            if (fill.HasValue)
            {
                var fc = fill.Value;
                fillBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(
                    fc.A, fc.R, fc.G, fc.B));
                fillBrush.Freeze();
            }

            // WPS Ribbon 不消费 alpha 通道，透明像素会被合成成灰色底纹；
            // 仅 WPS 用实色铺底，桌面宿主保持透明（依赖 alpha）。
            // 默认铺 Ribbon 浅灰底 #F5F5F7（服务 Ribbon 图标）；WinForms 调用方（如输入框
            // 工具栏 IconButton，暗黑模式下卡片底为深色）应通过 wpsBackground 传入实际背景色，
            // 否则 WPS 下位图四角会露浅灰底与深色卡片冲突。
            // 但若调用方自带自绘 plate（如 SendButton 的圆角蓝底），必须 transparent=true
            // 跳过铺底——否则不透明底会盖住圆角 plate，WPS 下图标退化为方块。
            var drawingVisual = new DrawingVisual();
            using (var dc = drawingVisual.RenderOpen())
            {
                if (false && !transparent)   // WinAgent 移植：无 WPS 宿主，铺底分支禁用
                {
                    var bgc = wpsBackground ?? SD.Color.FromArgb(0xFF, 0xF5, 0xF5, 0xF7);
                    var bgBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(
                        bgc.A, bgc.R, bgc.G, bgc.B));
                    bgBrush.Freeze();
                    dc.DrawRectangle(bgBrush, null, new Rect(0, 0, renderSize, renderSize));
                }
                if (fillBrush != null)
                    dc.DrawGeometry(fillBrush, null, transformedGeometry);

                dc.DrawGeometry(null, pen, transformedGeometry);
            }

            var bitmap = new RenderTargetBitmap(renderSize, renderSize, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawingVisual);

            using (var stream = new MemoryStream())
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                encoder.Save(stream);

                using (var decoded = new SD.Bitmap(stream))
                {
                    if (decoded.Width == pixelSize && decoded.Height == pixelSize)
                        return new SD.Bitmap(decoded);

                    var sized = new SD.Bitmap(pixelSize, pixelSize, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (var g = SD.Graphics.FromImage(sized))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                        g.DrawImage(decoded, 0, 0, pixelSize, pixelSize);
                    }
                    return sized;
                }
            }
        }

        private static readonly Dictionary<string, SD.Bitmap> Cache = new Dictionary<string, SD.Bitmap>();

        public static SD.Bitmap RenderCached(
            string key,
            string pathData,
            SD.Color stroke,
            double strokeThickness,
            Size viewSize,
            int pixelSize,
            SD.Color? fill = null,
            SD.Color? wpsBackground = null)
        {
            if (Cache.TryGetValue(key, out var existing)) return existing;
            var bmp = Render(pathData, stroke, strokeThickness, viewSize, pixelSize, fill, wpsBackground);
            Cache[key] = bmp;
            return bmp;
        }

        public static SD.Bitmap RenderCachedExact(
            string key,
            string pathData,
            SD.Color stroke,
            double strokeThickness,
            Size viewSize,
            int pixelSize,
            SD.Color? fill = null,
            SD.Color? wpsBackground = null,
            bool transparent = false)
        {
            if (Cache.TryGetValue(key, out var existing)) return existing;
            var bmp = RenderExact(pathData, stroke, strokeThickness, viewSize, pixelSize, fill, wpsBackground, transparent);
            Cache[key] = bmp;
            return bmp;
        }
    }
}
