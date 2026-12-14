using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Threading;
using WinAgent.Core.Configuration;
using WinAgent.Core.Llm;
using WinAgent.Core.Services;
using WinAgent.Services;

namespace WinAgent.UI.Wpf
{
    /// <summary>
    /// 婵犵數濮烽。钘壩ｉ崨鏉戝瀭妞ゅ繐鐗嗛悞鍨亜閹哄棗浜剧紒鍓ц檸閸欏啴宕洪埀顒併亜閹烘垵顏存俊顐ｅ灩缁辨帡顢欑喊杈╁悑闂佽桨绀佺粔鐟扮暦閻旂⒈鏁嗛柍褜鍓熼崺鈧い鎺戝€告禒閬嶆煛鐏炲墽娲撮柡浣瑰姈閹棃鏁愰崨顓＄窡缂傚倸鍊峰ù鍥ㄣ仈閹间礁鐓橀柟纰樷偓?UserControl闂傚倸鍊烽悞锔锯偓绗涘懐鐭欓柟杈鹃檮閸ゆ劖銇勯弽顐㈠壉闁轰礁顑嗛妵鍕籍閸屾粍鎲橀梺璇插閻擄繝寮婚悢鍏肩劷闁挎洍鍋撻柣蹇涗憾閺屾盯鎮㈤柨瀣闯缂備浇椴搁幑鍥х暦濮椻偓楠炲棜顦抽柣蹇旀崌濮婅櫣绱掑Ο灏栨（闂佺瀛╅悡锟犵嵁韫囨稑宸濋柡澶嬪灩椤旀帡姊洪悡搴㈡喐闁轰焦鎮傚鎶芥偐缂佹ê鈧數鎲搁悧鍫濈瑲濞存嚎鍊楃槐鎺楁偐閸愯尙浼囬梺闈涙处閸旀瑩鐛弽銊﹀缂佸鐏濋弫銈夋⒒婵犲骸浜滄繛璇х畵楠炴劖銈ｉ崘鐐櫆闂佸湱铏庨崰妤呭磹閸洘鐓熼柟鑸妽濞呭懎霉濠婂牏鐣烘慨濠冩そ楠炴劖鎯旈敐鍌涱潔婵＄偑鍊х€靛矂宕ｉ崘顔兼槬闁?
    /// 闂備浇顕ф鍝ョ礊婵犲偆鐒藉┑鐘崇閳锋棃鏌涢弴銊ョ仭闁稿顦伴妵鍕即濡も偓娴滈箖姊烘潪鎵槮缂佸鎸抽敐鐐测攽鐎ｅ灚鏅濋梺闈涚墕閻楀繒绮婚弻銉︹拺闁革富鍘肩敮鍫曟煟鎺抽崝鎴濐嚕婵犳艾惟闁宠桨鑳堕弻褔姊洪棃娑氱疄闁稿﹥娲熷畷姗€鍩€椤掑嫭鈷戦悷娆忓閸庢鏌涢妸銉э紞缂侇喖鐗撳畷鐔碱敃鐎ｎ偆娲寸€殿喖鐖煎畷褰掝敋閸涱剛纾藉┑锛勫亼閸婃牕顫忛悷鎳婃椽鎮㈡搴㈡闂侀潧绻堥崐鏇犲閸忓吋鍙忔慨妤€妫楅獮妤呮煟濠靛洨鐭嬬紒缁樼洴楠炲鎮欓弶鎴︾€烘繝纰夌磿閸嬫鍒掑▎鎾扁偓渚€骞樼拠鑼€炲銈嗗坊閸嬫捇鏌?+ 闂傚倷娴囧畷鍨叏閺夋嚚娲閵堝懐锛熼梺鍛婎殘閸庢劙宕崨瀛樼厱妞ゆ劧绲剧粈鈧梺姹囧€ら崳锝夊蓟濞戙垹鐒洪柛鎰ㄦ櫇椤︻參姊洪懡銈呮瀾闁圭懓娲濠氭晲婢舵稓绋忓銈嗗坊閸嬫挸鈹戦垾鑼煓闁哄本鐩崺锟犲磼濠х偓顫嶆俊鐐€栭弻銊ф崲濡櫣鏆﹂柨婵嗘缁剁偛鈹戦悩鎻掓殶缂佸缍婂缁樻媴閸涘﹤鏆堝┑顔硷功缁垶骞堥妸銉ф殝闁逛絻娅曢悘渚€姊洪悷鎵憼闁诡垰锕幃銏ゆ偂鎼达絼绱滈柣搴ゎ潐濞叉牕煤閻樿纾婚柟鐐儗濡插綊骞栫€涙◤顏呯閻愵剛绠鹃柟瀵稿仧閹冲啫鈹戦鑲╁缂佺粯绋撻崰濠囧础閻愬吀妗撻梻浣筋嚃閸ㄦ壆鈧矮鍗抽妴浣割潩鐠哄搫鑰垮┑鐐叉閸╁牆危閹绢喗鈷?
    ///   闂傚倸鍊烽懗鍓佸垝椤栫偛绀夋繛鍡樻尭閻掑灚銇勯幒宥堝厡闁靛棙甯″鍫曞煛閸屾侗妫冨Δ鐘靛仦閻楁粓鍩€椤掍胶鈯曢拑閬嶆煟閹惧崬鍔﹂柡宀嬬節瀹曘劑顢曢姀顫礄闂備胶鎳撶壕顓㈠磻閵堝懐鏆﹂柟鐑樺焾閻撱儵鏌涢幇灞藉暙椤?闂?闂傚倸鍊风粈渚€骞夐敓鐘冲仭闁靛鍎弸宥夋煛閸ャ儱鐏柛瀣槹閵囧嫰寮村Δ鈧禍楣冩倵濞堝灝娅橀柛鎾跺枎椤曪絿鎹勭悰鈩冪€婚梺缁樺姦閸撴氨娆㈤鈧娲嚒閵堝憛銏＄箾鐏炲倸鐏茬€规洘娲熷畷锟犳倻閸℃娅婇梻浣稿閸嬪懎煤閺嶎厽鍋い鏇楀亾闁哄本鐩崺鍕礃閿濆棴绱氬┑鐐存尰閸╁啴宕戦幘鍨涘亾鐟欏嫭绀€婵犫偓闁秴鐒垫い鎺戯功閸掓澘顭胯闁帮綁鎮伴鈧慨鈧柕鍫濇閸樹粙姊鸿ぐ鎺戜喊闁哥姵顨婂畷鐢稿焵椤掑嫭鈷戦柣鎴旀櫅婢ф煡鏌ｉ悢鍙夋珔妞ゆ洩缍佸畷濂稿即閻斿憡鐝梻浣告啞濞诧箓宕滃☉銏″仒?闂?闂傚倸鍊风粈渚€骞夐敓鐘冲仭闁靛鍎弸宥夋煛閸ャ儱鐏柛瀣槹閵囧嫰寮崹顔规寖缂佹儳褰炵划娆撳蓟閳ユ剚鍚嬮幖绮光偓鎰佹骄闂佹眹鍩勯崹鏉课涘┑瀣畺鐟滅増甯掗悙濠囨煏婢跺牆鍔氬┑顔芥礋閺屻倝宕瑰☉娆愮彋闂佸搫鏈惄顖涗繆閹间礁唯妞ゆ梻鍘ф竟鍕⒒?
    /// 闂傚倸鍊风粈渚€骞夐敓鐘冲仭闁靛鍎弸宥夋煛閸ャ儱鐏柛瀣槹閵囧嫰寮村Δ鈧禍楣冩⒑鏉炴壆顦︾紒澶嬫尦閿濈偛鈹戠€ｅ灚鏅㈤梺绋挎湰缁嬫帡宕伴弴鐔虹瘈闁汇垽娼ф禒婊堟煟濡も偓缁绘ê顕ｉ锕€浼犻柕澶涘瘜濞肩喎顪冮妶鍛闁瑰啿绻掔槐鐐哄炊椤掍胶鍘甸柣搴㈢⊕椤洨绮婚幘鎼闁绘劦浜滈悘鏌ユ煛瀹€瀣埌閾绘牠鏌嶈閸撴瑩婀侀梺鍛婃处閸樹粙锝為弴鐔虹闁糕剝蓱鐏忣參鏌￠崟鈺佸姦闁哄矉缍侀獮瀣倷閸℃ê鐏存?/ 闂傚倷绀侀幖顐λ囬锕€鐤炬繝闈涱儏绾惧鏌ｉ幇顒備粵闁?/ 婵犵數濮烽。钘壩ｉ崨鏉戝瀭妞ゅ繐鐗嗛悞鍨亜閹哄棗浜剧紒鍓ц檸閸欏啴宕洪埀?ID / 闂傚倸鍊风粈渚€骞夐敓鐘冲仭闁靛鏅涚壕鍦喐閻楀牆绗掓慨瑙勭叀閺岋綁寮崹顔藉€梺鍝勬媼閸撴瑩鈥﹂崸妤佸殝闁汇垻鍋ｉ埀顒佸笧缁辨帡鍩€椤掍礁绶為悗锝傛櫇缁犳艾顪冮妶鍡欏闁靛洦鐩畷鎴﹀箻瀹曞洦娈鹃梺鎼炲劵缁茶姤绂?ID 闂傚倸鍊烽悞锕€顪冮崹顕呯劷闁秆勵殔缁€澶屸偓鍏夊亾闁告劧缂氬Ч妤呮⒑閼测斁鎷￠柛鎾寸〒婢规洘绂掔€ｎ偆鍘搁悗骞垮劚妤犲憡鏅舵导瀛樺仺妞ゆ牗纰嶉ˉ婊堟煃閽樺妯€妤犵偞锕㈤獮鍥ㄦ媴缁嬪灝顥庢繝鐢靛У椤旀牠宕归崡鐑嗘富闁兼亽鍎扮换?
    /// 濠电姷鏁搁崕鎴犲緤閽樺娲晜閻愵剙搴婇梺绋跨灱閸嬬偤宕?闂傚倸鍊风粈渚€骞夐敍鍕殰闁绘劕顕粻楣冩煃瑜滈崜姘辨崲濞戙垹宸濇い鎾卞灩瀵即姊虹拠鈥崇仩閻庢凹鍣ｉ崺鈧い鎺嶈兌閳洟鏌ㄥ顒夌唵閻犻缚娅ｆ晥闂?SettingsViewModel CRUD 闂傚倸鍊风粈渚€骞夐敓鐘茬闁哄稁鍘介崑锛勬喐瀹ュ洤寮查梻濠庡亜濞诧妇绮欓幒妤€鐤炬い鎺戝閸婂爼鏌ｉ幇顓熺稇闁诲繐锕︾槐鎺楁偑閳ь剟宕归崼鏇炶摕闁炽儲鍓氶崥瀣煕濞戝崬鐏ｆい鏂款樀濮婅櫣绱掑Ο鐓庘拪闁诲繐绻戦悷鈺呭春閳ь剚銇勯幒鍡椾壕濠电姭鍋撻梺顒€绉寸壕濠氭煟閹邦剚鈻曟繛鎾愁煼閺屾稑鐣濋埀顒勫磻濞戞氨鐭嗛柛鈩冪⊕閳锋垿鏌涢…鎴濇珮闁稿孩鍔欓弻锝夊箻椤栨矮澹曢梻?
    /// </summary>
    public partial class ModelEditView : UserControl
    {
        // 闂傚倸鍊风粈渚€宕崸妤€鍌ㄦ繝濠傜墕绾惧鏌熼崜褏甯涢柣鎾冲暣閺屾稖绠涢幙鍐┬︽繛?闂傚倸鍊搁崐鐑芥倿閿曗偓椤灝螣閼测晝鐓嬮梻浣哥仢椤戝洭鎮电捄琛℃斀闁绘ê寮舵径鍕煛閸滀礁澧撮柡灞剧洴椤㈡洟鏁愰崶鈺冨帓闂?SettingsView 濠电姷鏁搁崑鐐哄垂閸洖绠伴柟缁㈠枛绾惧鏌熼崜褏甯涢柣鎾跺█閺岋綁濡舵惔锛勪画閻熸粍濡搁崨顖滐紲闁哄鐗勯崝宀勫传濞差亝鐓曢柍鍝勫暙娴犻亶鏌涢埞鎯т壕婵＄偑鍊栫敮鎺斺偓姘煎墴閹€愁潨閳ь剟寮?
        // 全部转发到 SettingsTheme 令牌（与 SettingsView 同源，由 SettingsDialog 构造时 Apply 明暗）。
        private static Brush AccentBrush => SettingsTheme.AccentBrush;
        private static Brush TextPrimary => SettingsTheme.TextPrimary;
        private static Brush TextSecondary => SettingsTheme.TextSecondary;
        private static Brush TextTertiary => SettingsTheme.TextTertiary;
        private static Brush DangerRed => SettingsTheme.DangerRed;
        private static Brush LeftBg => SettingsTheme.LeftPanelBg;
        private static Brush RightBg => SettingsTheme.WindowBg;
        private static Brush CardWhite => SettingsTheme.CardBg;
        private static Brush SelectedPill => SettingsTheme.NavSelectedBg;
        private static Brush HoverPill => SettingsTheme.HoverOverlay;
        private static Brush Divider => SettingsTheme.Divider;
        private static Brush InputBg => SettingsTheme.InputBg;
        private static Brush InputBorder => SettingsTheme.InputBorder;
        private static Brush ErrorBorder => new SolidColorBrush(Color.FromRgb(0xE0, 0x4B, 0x3B));

        private const double InputHeight = 32;

        // 闂傚倸鍊风粈渚€骞夐敓鐘虫櫔闂備胶顭堥敃銉╁箖閸屾凹鍤曢柡灞诲劚椤懘鏌曢崼婵囧櫧闁稿﹦鍋ゅ娲川婵犲嫮鐣甸柣搴㈠嚬閸ｏ絽顕ｉ幎钘夌骇婵炲棛鍋撶€靛矂姊洪棃娑氬闁瑰啿绻橀獮鍡涘醇閵忋垻锛?
        private readonly SettingsViewModel _vm;

        /// <summary>内嵌模式（2026-10-12 设置页 ZCode 化 P3a「原样挂载」）：true 时不建左栏分组树、
        /// 不建窗口按钮——宿主是设置窗模型页（外层已有供应商栏与窗框），初始选中由宿主经
        /// SelectModelNode 驱动。Suggest 引擎/卡片/保存流全部原样复用（零迁移，方案 R3 缓解）。</summary>
        private readonly bool _embedded;

        // 闂傚倸鍊风粈渚€骞夐敓鐘冲仭闁靛鍎弸宥夋煛閸ャ儱鐏柛瀣槹閵囧嫰寮崼鐔告闂佺顑嗛幐鎼佸煡婢跺ň鏋庢俊顖濆吹閺嗭附淇婇悙顏勨偓鏍蓟閵娾晜鍎楅柛宀€鍋熷畵渚€鏌熼悜妯诲婵℃彃鎼埞?
        private ComboBox _providerBox;
        private bool _suppressProviderChange; // 程序化回填供应商下拉时抑制 SelectionChanged 触发预设覆盖
        private List<string> _mergeKeys; // 供应商视图合并：同供应商多条配置的其余 key（保存时模型并入主配置后删除）
        private TextBox _baseUrlBox;
        private TextBox _apiKeyBox;
        private Button _toggleKeyBtn;
        private FluentSwitch _enabledSwitch;
        private double _temperatureValue = 0.3;
        private int _maxTokensValue = 4096;
        private bool _apiKeyChanged;
        private string _apiKeyValue = string.Empty;
        private bool _apiKeyVisible;
        private bool _updatingApiKeyPresentation;
        private ComboBox _protocolBox;

        // 闂傚倸鍊风粈渚€骞夐敓鐘茶摕闁挎繂顦粈澶屸偓骞垮劚椤︻垶鎮為崹顐犱簻闁硅揪绲剧涵鍫曟煕閺傝法效闁硅櫕宀搁崺锟犲川椤旀儳骞?ID 闂傚倷娴囧畷鐢稿磻閻愮數鐭欓柟杈鹃檮閸庢顭跨捄鐑樻拱妞ゎ偅娲樼换娑㈠幢濡ゅ啰缈遍梺缁樻⒒閸樠囨倶瀹曞洠鍋撶憴鍕婵炶尙濞€瀹?ID 闂傚倸鍊烽悞锕€顪冮崹顕呯劷闁秆勵殔缁€澶屸偓鍏夊亾闁告劧缂氬Ч妤呮⒑閼测斁鎷￠柛鎾寸〒婢规洘绂掔€ｎ偆鍘搁悗骞垮劚妤犲憡鏅舵导瀛樺仺?ComboBox闂?
        private readonly List<ComboBox> _modelIdCombos = new List<ComboBox>();
        private readonly List<ComboBox> _effortCombos = new List<ComboBox>();
        private readonly List<TextBox> _contextNumBoxes = new List<TextBox>();
        private readonly List<ComboBox> _contextUnitCombos = new List<ComboBox>();
        private StackPanel _modelIdStack;

        // 闂傚倷娴囧畷鐢稿磻閻愮數鐭欓柟杈鹃檮閸ゆ劖銇勯弽顐粶闁肩缍婇弻鐔虹磼閵忕姵鐏嶉梺缁樻尪閸庤尙鎹㈠☉銏犲耿婵☆垵妗ㄩ崚濠囨⒑閹肩偛鈧牠鎮ч悩璇茶摕闁绘棁娅ｇ壕鍏间繆椤栨碍鎯堟い顐㈤叄濮?
        private TextBlock _modelIdError;
        private TextBlock _baseUrlError;
        private TextBlock _statusHint; // 濠电姷顣槐鏇㈠磻閹达箑纾归柡鍥ュ灪閸嬪鈹戦崒婊庣劸缁炬儳娼￠弻鐔虹磼閵忕姵鐏堥弶鈺傜箞閺岋綀绠涢弴鐐板摋濠碘槅鍋勭€氭澘鐣烽悽绋跨闁规剚鍓欓柊锝呯暦閸洖惟鐟滃繘鎮鹃悽鍛娾拺閻庣櫢闄勫妯绘叏閸屾埃鏀介柍鈺佸暞缂嶆垶銇勯幘鐐藉仮鐎规洖鐖奸崺锟犲磼濞戞ê濮岄梻鍌氬€风粈浣革耿鏉堚晛鍨濇い鏍仜缁€澶嬩繆閵堝懏鍣瑰?

        // 闂傚倸鍊风粈渚€宕ョ€ｎ喖纾块柟鎯版鎼村﹪鏌ら懝鎵牚濞存粌缍婇弻娑㈠Ψ椤斿彞绮堕梺缁樻⒒閸樠囨倶瀹曞洠鍋撶憴鍕婵炶尙濞€瀹曟垿骞樼紒妯衡偓濠氭煢濡警妲烘い锔诲亜閳规垶骞婇柛濠冩礈閳ь剚鍝庨崝鎴﹀春閳?
        private readonly List<FetchedModel> _fetchedModels = new List<FetchedModel>();
        private Button _fetchBtn;
        private bool _isFetching;

        // 闂備浇顕ф鍝ョ礊婵犲偆鐒藉┑鐘崇閳锋棃鏌涢弴銊ョ仭闁稿顦伴妵鍕即濡も偓娴滈箖鎮楀▓鍨灆缂侇喗鐟╅悰顔锯偓锝庝簴閺€浠嬫煙闁箑澧繛鍛Ч濮?+ 闂傚倸鍊搁崐椋庢閿熺姴纾婚柛鏇ㄥ瀬閸ヮ剦鏁嬮柍褜鍓熼獮濠傗枎閹惧磭顓洪梺鎸庢磵閸嬫挾绱?
        private StackPanel _treeStack;
        private readonly List<Border> _treeNodes = new List<Border>();
        // 闂傚倸鍊烽懗鍫曘€佹繝鍥ф槬闁哄稁鍘介弲顏堟煟閻斿摜鐭屽褎顨呰灋闁告劦鍠栫粻姘舵煕閹伴潧鏋涚紒鈧€ｎ偁浜滈煫鍥ㄦ尰椤ワ紕绱掔紒妯虹伌闁哄瞼鍠栭幃鈩冩償閿濆棙鍠栭梻浣告惈鐞氼偊宕濋幋婵愬殨闁哄被鍎遍～鍛存煏閸繃顥戦柟绋挎嚇濮婅櫣鍖栭弴鐐测拤濡炪們鍔屽Λ婵嗙暦閹版澘围濠㈣泛顑囬崣鍡椻攽閻愭潙鐏︽い顓炴处閺呭爼鏁傞崜褏锛滃銈嗘礀閹冲酣鎮橀敐澶嬬厵鐎瑰嫰鍋婇崕鏂库攽閳ュ磭鍩ｇ€规洏鍔戦、娑樷槈濮樻瘷顒勬⒑鐠囨彃顒㈡い鏃€鐗犲畷浼村箳濡も偓绾惧鏌熼崜褏甯涢柣鎾卞劜缁绘盯骞嬮悜鍡欏姺闂佽绻樻禍鍫曞蓟濞戞埃鍋撻敐鍛暢闁诡喛鍋愮槐鎺楊敊绾拌京鍚嬪銈冨灪閿曘垽骞冨▎鎿冩晜闁告劦浜為悡澶愭⒒閸屾瑨鍏屾い銏狅躬瀹曟椽寮介鐔告珨闂佽崵鍠愮划搴㈡櫠濡も偓铻為柛鎰靛枛閺嬩胶鈧箍鍎卞Λ妤冩閻愮儤鐓曟い鎰剁秬婢规ê霉濠婂牏鐣洪柡灞剧〒娴狅箓鎮欓鍌涱吇闂?groupKey闂?
        // 左栏仅展示供应商分组（无子节点/折叠），分组点击直接进入该供应商的新增表单
        // 濠电姷鏁搁崑鐐哄箰閼姐倕鏋堢€广儱娲ㄩ惌娆撴煙鐎电鞋濠殿喗濞婇弻锛勪沪鐠囨彃濮庨梺姹囧€ら崳锝夊蓟濞戙垹鐒洪柛鎰靛幖椤ユ繈鏌ф导娆戠瘈婵﹨娅ｇ槐鎺懳熼崫鍕垫綋婵犵數濮崑鎾绘煕濡ゅ啫浜归柡瀣閺岀喐娼忛崜褏鏆犵紓浣哄閸犳绌辨繝鍥舵晬婵﹩鍘介崕鎾剁磽閸屾氨孝闁活剝鍋愬Σ鎰板箳濡や礁浜奸梺閫炲苯澧寸€规洏鍨虹缓鐣岀矙鐠囨拝绠撻弻锟犲礃閵娧冾暫缂備胶濮寸壕顓㈠箟閸濄儰娌悷娆欑稻閻庡姊洪棃娑氱疄闁稿﹥鐗犲鏌ヮ敆閸曨剙鈧爼鏌ｉ幇顓熺稇闁告柣鍊濋弻?groupKey 缂傚倸鍊搁崐宄邦渻閹烘梻鐭氶柛顐ｆ礀閸ㄥ倿鏌涢敂璇插箺妞ゎ偅娲熼弻宥夊传閸曨剙娅ら梺鍝勬媼閸撶喖寮诲☉銏╂晝闁绘灏欐禒楣冩⒑閸濆嫭顥滅紒缁樺姍濠€浣糕攽閻樿宸ラ柛鐔告尦椤㈡挸螖閸涱喚鍘遍梺闈涱焾閸庡磭绮荤紒姗嗘?闂?闂傚倸鍊风粈渚€鎮块崶褏鏆﹂柣銏㈩焾杩濋柣搴秵閸撴岸锝?
        private string _selectedKey;
        private string _activeGroup;
        // 闂傚倸鍊风粈渚€骞栭銈囩煋闁汇垻顭堥崹鍌炴煕韫囨稒锛熺紒璇叉閵囧嫰骞橀崡鐐典痪闂?Tag 闂傚倸鍊风粈渚€骞栭銈囩煋闁割偅娲栭崒銊ф喐韫囨拹锝夊箛閻楀牊娅㈤梺缁橆焾濞呮洖鈻嶉弽褉鏀芥い鏃€鏋绘笟娑㈡煕鐎ｎ亝顥炴繛鐓庮煼瀵噣宕煎┑鍫晣闂佽瀛╃粙鎺曟懌闂佺粯鎸堕崕鐢稿蓟閿熺姴宸濇い鎰╁灮娴煎牓姊洪悷鎵紞闁稿鍊曢悾鐑藉箳閹搭厾鍙嗛梺鍛婂壃閸愵煈鍤?= "g:<groupKey>"闂傚倸鍊烽悞锔锯偓绗涘懐鐭欓柟鐑樻⒒閻瑩鏌熸潏楣冩闁稿鍊栫换娑㈠幢濡纰嶇紓浣哄珡閸ャ劎鍙嗗┑鐐村灦閿氭い蹇ｄ簽缁?= "m:<modelKey>"
        private const string GroupTagPrefix = "g:";

        private bool _dirty; // 闂傚倸鍊风粈渚€骞栭銈傚亾濮樺崬鍘寸€规洝顫夌€靛ジ寮堕幋鐘垫毎濠电偞鎸婚崺鍐磻閹惧灈鍋撶憴鍕┛缂傚秳绶氶悰顔锯偓锝庡枟閸嬫劙鏌ц箛锝呬簼妞ゅ繒鍠栧娲传閸曞灚孝闂佸搫鎳忕粙鎴犲弲闂侀潧鐗嗛ˉ锟犳倻閽樺顦ㄥ銈嗘閸嬫劙藝椤愶附鈷戠紓浣癸供閻掔偓绻涢崨顔界鐎殿喗濞婇、姗€濮€閿涘嫬寮虫繝鐢靛仦閸ㄥ爼鈥﹂崶銊︽珷闁靛繈鍊栭悡娑樏归敐澶嬫锭闁逞屽墯閻楁粎鍒掔€ｎ亶鍚嬮柛鈩兠崝鍛存⒑闂堟稓澧曟繛灞傚姂椤㈡瑦寰勯幇顓涙嫼闂佺鍋愰崑娑㈠礉閵堝鐓曢悗锝庡墮娴犳粍銇勯鍕殻鐎规洘甯￠幃娆戔偓鐢殿焾婵攱绻濆▓鍨灍妞ゎ厼鐗婄粋宥夘敆閸曨偆鐓戦梺閫炲苯澧撮柡宀嬬秮閹晛顔忛鐓庡闂備礁鎽滈崰宥夊础閸愬樊鍤曟い鎰剁畱鍥存繝銏ｆ硾閿曘儵藟濠靛鈷戦柤濮愬€曢弸鎴炵節閵忊槄鑰块柟顕嗙節瀵挳濮€閿涘嫬骞愰梻浣侯焾閺堫剟鎳濋崜褑濮抽柤濮愬€楃壕?

        /// <summary>闂傚倷娴囧畷鍨叏閺夋嚚娲敇閵忕姷鍝楅梻渚囧墮缁夌敻宕曢幋婢濆綊宕楅崗鑲╃▏缂備讲鍋撻柛宀€鍋為悡娆撴煙椤栨稒绶茬悮姘舵⒑閹稿海鈯曟慨濠呭吹濡叉劙骞掑Δ鈧粻娑欍亜閹惧鐭嗘繛宀婁簽缁辨捇宕掑姣欍垺銇勯幋婵愭Ч濞?/summary>
        public event Action CloseRequested;

        /// <summary>缂傚倸鍊搁崐鐑芥倿閿曞倸绀夐柡宥庡幑閳ь剙鍟村畷銊╂嚋椤戞寧鐫忔繝鐢靛仦閸垶宕归崷顓犵焼闁告劦鍠楅悡鏇熺箾閹存繂鑸归柡瀣枔缁參骞嬮敂瑙ｆ嫼闂佸憡绋戦敃锕傚疮閼碱剛纾奸柣妯哄暱閻忛亶鏌曢崶銊ュ鐎规洘甯￠幃娆撳级閹存粎绱﹂梻鍌欒兌缁垰螞娴ｅ摜鏆﹂柣銏㈡暩娑撳秹鏌″畵顔肩灱閸炵敻鎮峰鍐鐎规洘鍨甸埥澶愬閻樿尙鈧參鎮峰鍛暭閻㈩垱甯炵槐鎺楀煛閸涱喚鍘介悷婊冪Ч楠炴顭ㄩ崨顖滅劶闂佸憡娲﹂崑渚€鍩€椤掍礁绗掓い顐ｇ箞椤㈡﹢鎮埀顒勬倶闁秵鈷戞慨鐟版搐婵″潡鏌涢悩宕囧⒌妤犵偛鍟粋鎺斺偓锝庘偓顓涙櫊閺屻劑寮崒娑欑彧闂佸憡顭囬弫璇差潖濞差亜宸濆┑鐘插€搁～宀勬⒑閸濄儱鏋庢繛纭风節楠炲啴鎮欓鎯т簼闂佸憡鍔戦崝灞筋嚕瀹勯偊娓婚柕鍫濇婢ь剛鐥弶璺ㄐх€规洘娲樼换婵嬪炊閵娧冨箞闂備礁婀遍崕銈夈€冮崱娑樻瀬闂侇剙绉甸悡娑㈡倶閻愬瓨鐏柛鏃傚枛閺岀喎鐣￠柇锕€鍓堕悗瑙勬礃缁繘藝閹绢喗鐓涢悗锝庝簻閳ь剚鎮傞垾鏃堝礃椤斿槈褔鏌涢妷銊ョ厫婵炲牊澹嗙槐鎾存媴娴犲鎽甸悗鍏夊亾闁告稑锕ｇ换?/summary>
        public bool Dirty => _dirty;

        private static readonly string[] EffortKeys = { "off", "low", "medium", "high", "max" };

        public ModelEditView(SettingsViewModel vm, string initialKey = null, bool embedded = false)
        {
            _vm = vm;
            _embedded = embedded;

            Background = RightBg;
            // 根 Foreground 设主题文字色：RadioButton/CheckBox/Label 等未显式设色的子控件继承，
            // 暗黑模式下不再是默认黑色不可读。
            Foreground = TextPrimary;
            // 字体链补 Win7 回退（Win7 无 "Microsoft YaHei UI"），与设置窗 SettingsView 同链
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

            var root = new Grid();
            if (!embedded)
            {
                // 左栏 196 与设置窗口侧栏一致：两窗口同宽时右栏可用宽相同，卡片宽度完全相等
                // （侧栏不同宽时同宽窗口下卡片恒差侧栏差，2026-09-22 探针实证）
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(196) });
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var left = BuildLeftPanel();
                Grid.SetColumn(left, 0);
                root.Children.Add(left);
            }

            var right = BuildRightPanel();
            Grid.SetColumn(right, embedded ? 0 : 1);
            root.Children.Add(right);

            Content = root;

            if (embedded) SetupInlineApply();   // P4 即时生效接线（InlineApply 分部）

            // 内嵌模式：初始选中由宿主（设置页供应商栏）驱动，这里不做默认选择。
            if (!embedded)
            {
                if (!string.IsNullOrEmpty(initialKey) && _vm.Models.Any(r => r.Key == initialKey))
                    SelectModelNode(initialKey);
                else
                {
                    // 左栏只展示已有模型的分组：默认选第一个模型；没有模型则直接进入「添加模型」表单
                    var first = _vm.Models.FirstOrDefault();
                    if (first != null) SelectModelNode(first.Key);
                    else SelectGroupNode("custom");
                }
            }
        }

        // 闂傚倸鍊风粈浣哄椤撱垹纾块柕鍫濐槸缁€澶愮叓閸ャ劎鈽夐柣銈夌畺閺岋紕浠︾拠鎻掑闂佺粯鎸婚惄顖炲蓟閻斿吋鍤嬫い鎺嗗亾濠德ゅГ缁绘盯宕ㄩ鍓х厜闂佸搫鑻粔褰掑箖濠婂吘鐔煎传閸曞灚缍傞梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩?
        //  闂備浇顕ф鍝ョ礊婵犲偆鐒藉┑鐘崇閳锋棃鏌涢弴銊ョ仭闁稿顦伴妵鍕即濡も偓娴滈箖姊烘潪鎵槮缂佸鎸抽敐鐐测攽鐎ｅ灚鏅濋梺闈涚墕閻楀繒绮婚弻銉︹拺闁革富鍘肩敮鍫曟煟鎺抽崝鎴濐嚕婵犳艾惟闁宠桨鑳堕弻褔姊洪棃娑氱疄闁稿﹥娲熷畷姗€鍩€?
        // 闂傚倸鍊风粈浣哄椤撱垹纾块柕鍫濐槸缁€澶愮叓閸ャ劎鈽夐柣銈夌畺閺岋紕浠︾拠鎻掑闂佺粯鎸婚惄顖炲蓟閻斿吋鍤嬫い鎺嗗亾濠德ゅГ缁绘盯宕ㄩ鍓х厜闂佸搫鑻粔褰掑箖濠婂吘鐔煎传閸曞灚缍傞梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩?

        private UIElement BuildLeftPanel()
        {
            var border = new Border
            {
                Background = LeftBg,
                BorderBrush = Divider,
                BorderThickness = new Thickness(0, 0, 1, 0)
            };

            var outer = new Grid();
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var title = new TextBlock
            {
                Text = Lang.T("modelEdit.manager"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 10)
            };
            Grid.SetRow(title, 0);
            outer.Children.Add(title);

            // 新增模型入口：左栏只显示已有模型的分组，空的预设分组不展示，统一从这里新建
            var addModelBtn = MakeSmallButton(Lang.T("modelEdit.addModel"), true);
            addModelBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            addModelBtn.Margin = new Thickness(12, 0, 12, 8);
            addModelBtn.Click += (s, e) =>
            {
                // 新增模型：始终进入空表单（供应商可展开选择），不经过供应商视图
                _selectedKey = null;
                _activeGroup = "custom";
                ApplySelectionHighlight();
                LoadNewForGroup("custom");
            };
            Grid.SetRow(addModelBtn, 1);
            outer.Children.Add(addModelBtn);

            _treeStack = new StackPanel();
            var viewer = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = _treeStack,
                Background = Brushes.Transparent,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            ApplySubtleScrollBarStyle(viewer, LeftBg);
            Grid.SetRow(viewer, 2);
            outer.Children.Add(viewer);

            border.Child = outer;
            RebuildTree();

            // 闂備浇顕ф鍝ョ礊婵犲偆鐒藉┑鐘崇閳锋棃鏌涢弴銊ョ仭闁稿顦伴妵鍕棘閸喒鎸冮梺娲诲幗瀹€鎼佸蓟瑜戠粻娑橆潩閸忚偐绉锋俊鐐€曠换鍫ュ磹閺団懇鈧妇鎹勯妸锕€纾梺鍛婄箓鐎氶攱绂掓ィ鍐┾拺閺夌偞澹嗙拹浼存煕閿濆繒绉柣娑卞櫍楠炲洭顢橀悢濂夆偓鎾绘⒑閼姐倕鏋戝鐟版閵囨劕鐣濋崟顑芥嫼闂佸憡绋戦敃銉╂偂閻斿吋鐓曢柡鍌氭健閸欏嫰鏌熼璇插祮濠碉紕鍏橀崺鈩冩媴閾忕懓骞€?
            border.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ChangedButton != MouseButton.Left) return;
                var src = e.OriginalSource as DependencyObject;
                while (src != null)
                {
                    if (src is Border b && b.Tag is string) return; // 闂傚倸鍊烽懗鍓佸垝椤栫偛绀夋繛鍡樻尭閻掑灚銇勯幒宥堝厡妞ゎ剙銈搁弻娑橆潨閸℃鈷嬮梺鍝勫閳ь剚鍓氶崥瀣煕閳╁喚娈樺ù鐓庢处缁绘繄鍠婂Ο娲绘綉闂佸憡鐟ラ崯鎾嵁閸愩劉鏋庨柟鐐綑閸擃剟姊洪崨濠勭細闁稿孩濞婅棟妞ゆ梻鏅粻楣冩煙鐎电浠﹂悘蹇ｅ幘缁辨帗寰勭仦鐐瘎闂侀€炲苯澧柤褰掔畺椤㈡牗寰勬繝鍕?
                    if (ReferenceEquals(src, border)) break;
                    src = VisualTreeHelper.GetParent(src);
                }
                CaptionDragRequested?.Invoke();
                e.Handled = true;
            };
            return border;
        }

        // 闂傚倸鍊搁崐鐑芥倿閿曚降浜归柛鎰典簽閻捇鎮楅棃娑欐喐缁惧彞绮欓弻鐔煎箲閹伴潧娈梺鍝勵儎缁舵岸骞冨Δ鈧埥澶娾枎濞嗗繐褰嗙紓鍌欑劍婢у酣寮查悩璇茶摕闁炽儲鍓氶崥瀣煕閳╁喚娈橀柛妯诲姉缁辨挻鎷呮禒瀣懙闂佽崵鍣︽俊鍥╁垝濮樿泛纭€闁绘劏鏅滈弬鈧梻浣虹《閸撴繈鎮烽敃鍌氱疅?闂傚倸鍊风粈渚€骞夐敍鍕殰闁绘劕顕粻楣冩煃瑜滈崜姘辨崲濞戙垹宸濇い鎾卞灩瀵即鎮楃憴鍕８闁稿孩鐓￠獮鍡涘籍閸惊褔鏌涢妷顔惧帥闁哥啿鍋撻梻鍌氬€烽悞锕傛儑瑜版帒鏄ラ柛鏇ㄥ灡閸嬪倸顭跨捄鐑樻拱妞?
        private void RebuildTree()
        {
            _treeStack.Children.Clear();
            _treeNodes.Clear();

            // 闂傚倸鍊烽懗鍫曘€佹繝鍌楁灃婵炴垯鍨洪弲婵嬫煏閸繍妲哥紒鈧崟顖涚厓闁靛鍎抽崢鏃堝箹鏉堝墽绋婚悗姘哺閺岀喓绱掑Ο杞板垔濠电偟鍘у畷顒勫煘閹达箑鐓￠柛鈩冾殘娴犳岸姊洪柅鐐茶嫰婢ь喚鐥紒銏犲籍闁糕斁鍋撳銈嗗笒閸婃悂宕㈢€涙﹩娈介柣鎰綑婵牏鈧灚婢樼€氼厾鎹㈠┑瀣＜婵犻潧妫涘Σ娲⒒閸屾瑧顦﹂柟鑺ョ矒瀹曠増鎯旈埈銉︾☉铻栭柛娑卞幖閻庮參鏌熼懝鐗堝涧缂佽尪娉曟竟?
            var byGroup = new Dictionary<string, List<ModelRow>>();
            foreach (var row in _vm.Models)
            {
                var gk = ModelGrouping.GroupKey(row.Model);
                if (!byGroup.ContainsKey(gk)) byGroup[gk] = new List<ModelRow>();
                byGroup[gk].Add(row);
            }

            // 婵犵數濮烽弫鎼佸磻閻愬搫绠扮紒瀣儥閸ゆ洟鏌涢锝嗙闁稿鍊块幃妤呮晲鎼粹€茬按婵炲瓨绮嶇划鎾诲蓟濞戞ǚ鏀介柛鈩冾殢娴尖偓缂備胶鍋撳妯肩矓瑜版帒钃熼柕濞垮劗濡插牊绻涢崱妤冪闁逛粙娼ч—鍐Χ韫囨洖鐭濋梺鍝勬噺缁诲牓鐛箛鏇楀亾閿濆骸鏋涚紒鐘虫皑閹茬顓兼径瀣闂佸憡鍔﹂崰妤呮偂閺囥垺鐓熼柡鍐ㄧ墛閺佽鲸銇勯妷锝呯仾闁靛洤瀚幆鏃堝焺閸愩劍鐏庨柣搴㈩問閸犳骞冮崒姘煎殨闁汇垹鎲￠崑銊╂⒒閸喓鈯曢柣蹇撻叄濮婄粯鎷呮笟顖滃姼缂備胶绮崝娆撳箖瑜旈幃娆撳垂椤愵偅缍楅梻鍌欑贰閸撴瑧绮旂€靛摜鐭嗛柛鎰典簴閸嬫捇鐛崹顔煎闂佺粯顨呴敃锕傚焵椤掍浇澹樼紓宥咃躬瀵鈽夐姀鐘电潉闂佺鏈鎾Ψ閳哄倻鍘告繛杈剧秮濞佳囧焵椤掍胶绠為柣娑卞枤閳ь剨缍嗛崰妤呭磻椤忓懌浜滈柡宥冨妿椤ｅ弶銇勯弬鎸庡枠闁哄矉绲鹃幆鏃堝Χ鎼淬垻绉烽梻浣规た閸欏酣宕板鍗炲灊濠电姵纰嶉崑鍕煕韫囨洖甯堕柛鎿冨弮濮婃椽宕ㄦ繝鍐槱婵炲瓨绮庨崑鐐差焽婵犳艾绫嶉柛顐ｇ箘椤旀劙鏌ｆ惔銏⑩姇閽冮亶鏌ｉ幘鍗炲姦闁哄矉绻濆畷銊╊敃閵忣澀绱欓梻浣芥〃缁€浣虹矓閻熸壆鏆﹂柣鎾冲瘨閻撱儵鏌涘☉鍗炵仭闁哥姵甯″缁樼瑹閳ь剙顭囬懡銈嗗闁绘梻鍘х粈澶愭煙鏉堟儳鐦滈柡浣风窔閺屾盯濡烽鐓庮潻闂佸憡鍨规繛鈧柡灞剧洴椤㈡洟鏁愰崱娆樻К婵犵數鍋涢幏鎴犳崲濠靛钃熼柨婵嗩槸鎯熼梺闈涱槶閸庣儤瀵奸幒鏃傜＝?
            var renderOrder = ModelGrouping.Order.ToList();
            foreach (var presetGroup in ModelPresets.All.Select(ModelGrouping.PresetGroupKey).Distinct())
                if (!renderOrder.Contains(presetGroup)) renderOrder.Add(presetGroup);
            foreach (var gk in byGroup.Keys)
                if (!renderOrder.Contains(gk)) renderOrder.Add(gk);

            foreach (var gk in renderOrder)
            {
                RenderGroupNode(gk, byGroup);
            }

            ApplySelectionHighlight();
        }

        // 婵犵數濮烽弫鎼佸磻閻愬搫绠扮紒瀣儥閸ゆ洟鏌涢锝嗙闁稿鍊块幃妤呮晲鎼粹剝鐏堢紒缁㈠幐閸嬫捇姊绘担鍛婃儓婵炶绠戦悾婵嬪箹娴ｇ鎯為柣搴秵娴滄鍩€椤掍礁绗掓い顐ｇ箞椤㈡﹢鎮╅锝庢綌缂傚倸鍊烽梽宥夊礉瀹ュ鍋傞柍銉ョ－閺嗭附銇勯弽顐粶妤犵偑鍨烘穱濠囶敍濠靛棗鎯為梺閫炲苯澧婚柛鐘崇墵濠€渚€姊虹紒姗嗙劷闁稿簺鍊楀☉鍨偅閸愨晝鍘梺鎼炲劘閸斿酣骞婇崶顒佺厵鐎规洖娲ゆ禒杈┾偓瑙勬礃鐢帡鈥﹂妸鈺佺鐟滃秶鈧灚鐓″缁樻媴閸涘﹤鏆堥梺鑽ゅ枂閸庣敻寮崘顔嘉у璺猴功閻撴垿姊洪崨濠冨瘷闁逞屽墴瀹曟垿骞橀弬銉︻潔濠电偛妫楃换鎰帮綖瀹ュ應鏀介柣鎰暯閹凤繝鏌涢妸銉у煟妤犵偛妫濆畷鐔碱敍閿濆棙娅旈梻浣虹《閸撴繈鎮疯钘濋柍鍝勬噺閳锋垿鏌涘┑鍡楊伀濠⒀勬礃閵囧嫰鏁傞悙顒佹瘓闂侀潧妫楅崐鍧楀春閿熺姴绀冮柍杞扮贰閳ь剚鐩铏圭磼濡搫袝闂佸憡鎸婚悷鈺呭箖濡綍鏃堝川椤旀儳骞愰梻浣稿閸嬪懐鎹㈠鍛傦綁骞栨担鍦幈闂佺懓鐡ㄩ弻锟犲磻閹捐鏄ラ幖绮瑰墲閹癸綁鏌熸搴♀枅妤犵偞鎹囬獮鎺戔攽閸パ屾婵犵數濮烽。钘壩ｉ崨鏉戝瀭妞ゅ繐鐗嗛悞鍨亜閹哄棗浜剧紒鍓ц檸閸欏啴宕洪埀顒併亜閹烘垵鈧悂宕㈢€涙﹩娈介柣鎰皺瀛濆銈嗘尭閵堢鐣烽崡鐐嶇喖鏌ㄧ€ｎ兛绨风紓鍌氬€搁崐椋庢媼閺屻儱纾婚柟鍓х帛閻撶喐鎱ㄥ鍡楀⒒闁搞倗鍠撶槐鎺楀焵?
        private void RenderGroupNode(string gk, Dictionary<string, List<ModelRow>> byGroup)
        {
            // 只渲染已有模型的分组：空的预设分组不再展示（新增模型走左栏「添加模型」按钮）
            bool hasModels = byGroup.ContainsKey(gk) && byGroup[gk].Count > 0;
            if (!hasModels) return;

            // 分组节点只显示供应商名（不显示模型数量）
            var groupLabel = ModelGrouping.Label(gk);

            // 闂傚倸鍊风粈渚€骞栭锕€纾圭紒瀣紩濞差亝鏅查柛娑变簼閻庡姊洪棃娑氱畾闁逞屽墮绾绢厾绮ｉ悙鐢电＜缂備降鍨归獮鏍煙閸愬弶鍞夐柣蹇斿姍濮婄粯鎷呴搹鐟扮闂佸憡姊归〃鍛村煝瀹ュ顫呴柕蹇婃濞肩喐绻涢弶鎴濇倯婵炲吋鐟╅幃?闂?缂傚倸鍊搁崐鐑芥嚄閼搁潧鍨旀い鎾卞灩閸屻劌鈹戦崒婊庣劸濡楀懘姊洪崫鍕殭闁绘锕鏌ヮ敆閸曨剛鍘卞銈嗗姂閸婃洟寮告惔顫簻妞ゆ劧绲介悘鎾煛?闂傚倷娴囬褏鎹㈤幒妤€纾婚柣鎰梿濞差亜鍐€妞ゆ劧缍嗗鐔兼⒑绾懏褰ч梻鍕瀵? 闂傚倸鍊风粈渚€骞夐敓鐘冲殞闁告挆鍛厠闂佽鍨辨竟瀣矗閸ф鈷掑ù锝囨嚀椤曟粎绱掔€ｎ偄鐏撮柟顔ㄥ棛鐤€婵炴垶顭囬敍娑㈡⒑閹稿海绠撴い锔诲灣缁?闂傚倸鍊风粈渚€骞栭锕€纾归柣鐔煎亰閻斿棙鎱ㄥ璇蹭壕閻犱警鍨堕弻娑㈠箛閸忓摜鍑归柣搴㈢瀹€鎼佸蓟閺囩喎绶為柛顐ｇ妇閸嬫挸螖娴ｉ€涙唉闂佸搫鍟悧鍡欑不瑜版帗鍊垫繛鎴烆伆閹达附鍋傞柕澶嗘櫆閻撴盯鏌涘☉鍗炰簻闁诲繑鐓￠弻?
            var node = MakeGroupFolderNode(gk, groupLabel);
            _treeStack.Children.Add(node);
        }

        // 濠电姷鏁搁崑鐐哄箰閼姐倕鏋堢€广儱娲ㄩ惌娆撴煙鐎电鞋濠殿喗濞婇弻锛勪沪鐠囨彃濮庨梺姹囧€ら崳锝夊蓟濞戙垹鐒洪柛蹇婃櫆閸ㄥ潡骞冨Δ鍜佹晩婵炴潙楠哥紞濠囧箖閳哄懏鍊绘俊顖滎儠閳ь剚鍔欏娲濞戞瑥顦╅梺鑽ゅ暱閺呯娀鐛繝鍥ㄥ€烽柛婵嗗閿涙粌鈹戦悩璇у伐闁哥啿鏅犲畷鐘诲冀椤撶啿鎷洪梺鍦焾濞寸兘鍩婇弴銏＄厾闁革富鍘兼禍鍓х磼鐎ｎ亷榫氱紒鐘崇洴瀵噣宕掑鍕疄闂佽崵鍠愮划宀€鈧稈鏅犻獮鍫ュΩ閵壯勬畷闂佸憡娲﹂崑鍡涙偂閹达附鈷戠紓浣广€為幋锔绘晩闁哄稁鍘奸懜褰掓煙缂佹ê淇柣?+ 闂傚倸鍊风粈渚€骞夐敓鐘冲殞闁告挆鍛厠闂佽鍨辨竟瀣矗?+ 闂傚倷娴囬褏鈧稈鏅濈划娆撳箳濡も偓缁€澶嬬箾閸℃ɑ灏潻婵嬫倵楠炲灝鍔氭い锔诲灦瀵憡鎷呯拠銉ョ秺瀹曟宕楅懖鈺冣枏婵犵數鍋涢幊宀勫磹濠靛钃熼柕濞垮劗濡插牊绻涢崱妯虹仧闁逞屽墯鐢繝寮诲☉姘ｅ亾閿濆懎顣抽柟顔垮亹缁辨帡顢欑喊杈╁悑濡炪們鍨洪敃銏ゅ箖濞嗘搩鏁傞柛鎰典簽閻撳姊婚崒娆掑厡妞ゃ垹锕畷娲冀椤撶喐娅旈梺?闂傚倷娴囬褏鎹㈤幒妤€纾婚柣鎰梿濞差亜鍐€妞ゆ劧缍嗗鐔兼⒑绾懏褰ч梻鍕瀵煡顢楅崒妤€浜鹃柛蹇擃槸娴滈箖姊洪柅鐐茶嫰婢у鈧娲橀崹鍧楀极閹邦厼绶炲┑鐘叉啗閺囥垺鍊垫鐐茬仢閸旀碍绻?闂傚倸鍊风粈渚€骞栭锕€纾归柣鐔煎亰閻斿棙鎱ㄥ璇蹭壕閻?
        private Border MakeGroupFolderNode(string groupKey, string label)
        {
            var item = new Border
            {
                Height = 30,
                Margin = new Thickness(6, 0, 6, 2),
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Tag = GroupTagPrefix + groupKey
            };
            var sp = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0)
            };
            // 闂傚倸鍊烽懗鍫曘€佹繝鍥ф槬闁哄稁鍘介弲顏堟煟閻斿摜鐭屽褎顨呴～蹇涙嚒閵堝懎鐏婃繝鐢靛У閸戝綊寮崶顒佺厽闁规澘鍚€缁ㄩ绱?闂?闂傚倸鍊烽懗鍫曘€佹繝鍥ф槬闁哄稁鍘介弲顏堟煟? / 闂?闂傚倷娴囬褏鎹㈤幒妤€纾婚柣鎰梿濞差亜鍐€妞ゆ劧缍嗗?闂傚倸鍊烽悞锔锯偓绗涘懐鐭欓柟鐑樻⒒閻瑩鏌熼幑鎰靛殭缁炬儳顭烽弻銊モ攽閸♀晜笑缂備讲鍋撻柛鏇ㄥ灡閸嬶綁鏌涢妷顔荤盎闁汇劍妞介弻锟犲幢濡ゅ鍚梺鍝勬湰缁嬫垿鍩㈡惔鈭ョ喖宕烽鐐叉瘓婵犵數濮甸鏍窗閺嶎厽鍎楅柛灞炬皑閺?闂傚倷娴囬褏鎹㈤幒妤€纾婚柣鎰梿濞差亜鍐€妞ゆ劧缍嗗鐔兼⒑绾懏褰ч梻鍕瀵煡顢楅崟顒€鈧爼鏌ｉ幇顖涚【濞存粌缍婇弻锝夋偄閸濄儳鐤勯梺璇″枛閸㈡煡鍩㈡惔鈾€鏋庨柟瀵稿У濞堟悂鏌ｉ悢鍝ョ煁婵犮垺锕㈠畷鎰板垂椤曞懎娈ㄥ銈嗗笒鐎氼剛鐥缁绘盯宕卞▎蹇庡濠?
            sp.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            // 闂傚倸鍊风粈渚€骞夐敓鐘冲仭闁靛鏅涢崒銊╂煛瀹ュ骸骞栭柣銈夌畺閺屾盯顢曢敐鍡欘槬閺夆晜绻堥幃妤呭礂婢跺﹣澹曢梺璇插嚱缂嶅棝宕滃☉鈶哄洭顢橀姀鈾€鎷洪梻鍌氱墛缁嬫帡藟濠婂懐纾煎璺烘湰閺嗩剛鈧鍠氱划顖滄崲濠靛绀冮柍鍝勫€昏ぐ鍧楁⒒娴ｈ櫣甯涢柛鏃€鐗曢…鍥р枎閹存繄绛忛梺闈╁瘜閸樺墽澹曟總鍛婄厓?
            item.Child = sp;

            // 闂傚倸鍊烽懗鍓佸垝椤栫偛绀夋俊銈呮噷閳ь兛鐒︾换婵嬪礃瑜忕粻姘渻閵堝棙灏柛銊︽そ瀹曟劙鎮滈懞銉㈡嫼濡炪倖鍔х徊鍧楀煡婢舵劖鐓熼柨鏃傛櫕閻﹪妫佹径鎰叆婵犻潧妫欓ˉ鐐烘煙椤栨氨澧㈢紒杈ㄥ笚濞煎繘濡歌閸ｆ澘鈹戦埥鍡椾簻闁哥喐鎸抽獮鍐ㄢ枎韫囧﹥鐏侀梺鍓茬厛閸犳寮抽姀鐘斀闁绘﹩鍠栭悘顏堟煕鎼绰板仮妤犵偞鎹囬、鏃堝幢濮楀棙缍? 闂傚倷绀侀幖顐λ囬锕€鐤炬繝濠傛噽閻瑩鏌熸潏鍓х暠闁活厽顨婇弻娑㈠焺閸愵亖妲堝┑鈽嗗亝閿曘垽寮婚埄鍐ㄧ窞閻庯綁娼ч崝宀勬⒑閸濆嫷妲告い顓犲厴楠炲啳銇愰幒鎴犲€為梺闈涱槶閸庤鲸鎱ㄥ鍥╃＝濞达綀濮ょ涵楣冩煟韫囨柨鍝烘鐐叉瀵噣宕煎┑鍥舵闂備礁婀遍…鍫⑩偓娑掓櫊閹?
            item.MouseLeftButtonUp += (s, e) =>
            {
                SelectGroupNode(groupKey);
            };
            item.MouseEnter += (s, e) => { if ((string)item.Tag != CurrentSelectionTag()) item.Background = HoverPill; };
            item.MouseLeave += (s, e) => { if ((string)item.Tag != CurrentSelectionTag()) item.Background = Brushes.Transparent; };

            _treeNodes.Add(item);
            return item;
        }

        // 闂傚倸鍊烽懗鍫曘€佹繝鍥ф槬闁哄稁鍘介弲顏堟煟?闂傚倷娴囬褏鎹㈤幒妤€纾婚柣鎰梿濞差亜鍐€妞ゆ劧缍嗗鐔兼⒑绾懏褰х紒鐘冲灴閹锋垿鎮㈤崗鑲╁幍闂備緡鍙忕紓姘舵焽椤栫偞鐓曢柕鍫濇媼閸庡繘鏌曢崱妯虹瑨妞ゎ偅绻堥、姗€鎮╅锝庢綌缂傚倸鍊烽梽宥夊礉瀹ュ鍋傞柍銉ョ－閺嗭附銇勯弽顐粶妤犵偑鍨烘穱濠囶敍濠靛棗鎯為梺閫炲苯澧婚柛鐘崇墵濠€渚€姊虹紒姗嗙劷闁稿簺鍊楀☉鍨偅閸愨晝鍘梺鎼炲劘閸斿酣骞婇崶顒佺厸濞达絽鎽滆倴婵炲濯寸粻鎾崇暦閹扮増鍋勫瀣鐠佹煡姊婚崒姘偓鐑芥倿閿曚降浜归柛鎰典簽閻捇鎮楅棃娑欐喐缁惧彞绮欓弻鐔煎箲閹伴潧娈梺鍛婂姀閸?
        // 左栏无子节点，分组不再折叠（ToggleGroupCollapse 已移除）

        // 闂傚倷娴囬褏鈧稈鏅濈划娆撳箳濡も偓缁€澶愭煛瀹擃喖鐬奸崝宄邦渻閵堝棛澧遍柛瀣仱瀹曟洘鎯旈～顑跨盎闂佸搫鍊藉▔鏇熺閵忋倖鎳氶柨鐔哄У閳锋垹绱撴担濮戭亝鎱ㄦ径瀣闁告侗鍋勯悘顔戒繆閸欏濮囬柍璇查叄楠炲鎮╃喊澶岄棷闂傚倷绀侀崯鍧楀箹椤愩倐鍋撳鐓庢灓缂侇喚绮换婵嗩潩椤撶姴骞愰梻浣告啞濞诧箓宕戦崟顖氱厱闁哄啫鐗婇悡蹇涙煕閵夛絽濡奸柛婵婃閳ь剝顫夊ú婊堝礂濡绻嗛柟闂寸鍥撮梺鎼炲労娴滅偟绮婚弻銉︹拺闁革富鍘肩敮鍫曟煟鎺抽崝鎴濐嚕婵犳艾惟闁宠桨鑳堕弻褔姊洪棃娑氱疄闁稿﹥娲栬灋婵せ鍋撻柡灞剧洴婵＄兘顢涢悙鎼偓宥咁渻閵堝棗濮屾俊顐㈠閳ワ箓宕稿Δ鈧柋鍥煛閸ヮ煈娈斿ù婊呭亾缁绘盯骞嬮悙瀵告闂佺懓妯婇崳锝咁潖?
        // 左栏仅供应商分组节点，模型子节点已移除（MakeModelChildNode 不再使用）

        // 闂備浇宕甸崰鎰垝鎼淬垺娅犳俊銈呮噹缁犱即鏌涘☉姗堟敾婵炲懐濞€閺岋絽螣閼测晛绗￠梺缁樺笩椤曆団€︾捄銊﹀磯濞撴凹鍨辨瓏闂備礁鎲￠敃鈺呭礈閻旂厧钃熼柕鍫濐槸娴肩娀鏌涢弴銊ヤ簮闁稿鎸荤换婵嗩潩椤掑偊绱遍梻浣瑰缁诲倿藝娴兼潙纾?Tag闂傚倸鍊烽悞锔锯偓绗涘懐鐭欓柟杈鹃檮閸嬪鏌涘☉鍗炵仭妞ゆ劒绮欓弻娑⑩€﹂幋婵呯凹闂佺娴烽崰鏍蓟閿熺姴纾兼繛鎴烇供閸ゅ鈹戦悙鍙夊櫣闁活厼鍊垮濠氬Χ婢跺﹣绱堕梺鍛婃处閸嬧偓闁稿鎸荤换婵嗩潩椤掑偊绱遍梻浣瑰缁诲倿藝椤栨粎涓嶉柨婵嗩槹閻撴稓鈧鎼╅崰鏍箠韫囨稑绠熼柕鍫濐槹閳锋垿鏌涘┑鍡楊伌婵＄嫏鍛＜閺夊牄鍔嶇粈鈧柣鎾卞€曢湁闁绘挸娴烽幗鐘绘煛?
        private string CurrentSelectionTag()
        {
            // 左栏只有供应商分组节点：新增/编辑都高亮所属分组（编辑时 _activeGroup 由 SelectModelNode 同步设置）
            if (!string.IsNullOrEmpty(_activeGroup)) return GroupTagPrefix + _activeGroup;
            return null;
        }

        private void ApplySelectionHighlight()
        {
            var sel = CurrentSelectionTag();
            foreach (var n in _treeNodes)
            {
                n.Background = (string)n.Tag == sel ? SelectedPill : Brushes.Transparent;
            }
        }

        // 闂傚倸鍊烽懗鍓佸垝椤栫偛绀夋繛鍡樻尭閻掑灚銇勯幒宥堝厡闁靛棙甯″鍫曞煛閸屾侗妫冨Δ鐘靛仦閻楁粓鍩€椤掍胶鈯曢拑閬嶆煟閹惧崬鍔﹂柡宀嬬節瀹曘劑顢曢姀顫礄闂備胶鎳撶壕顓㈠磻閵堝懐鏆﹂柟鐑樺焾閻撱儵鏌涢幇灞藉暙椤?闂?闂傚倸鍊风粈渚€骞栭锕€纾归柣鐔煎亰閻斿棙鎱ㄥ璇蹭壕閻犱警鍨堕弻娑㈠箛闂堟稒鐏堢紓?
        // internal（2026-10-12 设置页 P3a）：内嵌宿主按供应商组驱动选中（合并视图）。
        internal void SelectGroupNode(string groupKey)
        {
            _selectedKey = null;
            _activeGroup = groupKey;
            ApplySelectionHighlight();
            LoadGroupView(groupKey); // 点击供应商 → 显示该供应商的模型及其资料（编辑视图）
        }

        // 闂傚倸鍊烽懗鍓佸垝椤栫偛绀夋俊銈呮噹缁犵娀鏌熼崜褏甯涢柛瀣ㄥ€栫换娑㈠幢濡纰嶇紓浣哄珡閸ャ劎鍙嗗┑鐐村灦閿氭い蹇ｄ簽缁?闂?缂傚倸鍊搁崐鎼佸磹閹间礁纾圭憸鐗堝笚閸嬪鏌ｉ幇顒備粵妞ゆ劘濮ら妵鍕箛閸撲胶鏆犵紓浣哄У閸ㄧ敻濡撮幒鎴僵妞ゆ帒锕ゆ慨娑氱磽娴ｆ彃浜鹃梺鍛婃处閸ㄩ亶鎮￠弴鐔稿弿婵妫楁晶顖涚節閳ь剟鎮ч崼婊呯畾闂佺粯鍔栬ぐ鍐焵椤掑喚鍤欓柍钘夘樀閹粙宕滈崣澶嬫珦闂備胶鍘ч～鏇㈠磹濡ゅ拋鏁婇柡鍐ㄧ墛閳锋垹绱掔€ｎ厽纭剁紒鐘虫緲椤儻顦查梺甯到閻ｇ兘宕崟搴㈡瀹曘劑顢橀悤浣诡棨闂傚倷鐒﹂幃鍫曞磿婵犳碍鈷旈柛鏇ㄥ灱閺佸啴鏌﹀Ο渚▓闁绘柨妫濋弻娑㈠箻閼碱剙濡介梺鎼炲€愰崑鎾绘⒒娴ｅ憡鍟為柛鈺侊功濡叉劙寮撮悢渚祫闂佹寧娲栭崐鎼佸础閹惰姤鐓熼柟閭﹀枟閺嗏晠鏌ㄥ☉娆戞创婵﹥妞介獮鎰償閿濆倹顫嶉梻浣稿悑濡炲潡宕归崼鏇犲祦闁糕剝顭囬悷褰掓煃瑜滈崜娆撴偩瀹勯偊娼╂い鎴ｅГ閻庡妫呴銏″婵炲弶锕㈤獮澶愬Χ閸℃洜绠氶梺缁樺姦娴滄粓鍩€椤掍胶绠為柛鈹惧亾濡炪倖甯婇懗鍫曞Υ閹烘鐓熼柣鏂挎憸缁犵偤鏌＄仦鍓р槈闁宠楠歌灒闁惧繘鈧稒妯婂┑锛勫亼閸娿倝宕戦崟顐嬫稑鈹戠€ｎ亝鐎?
        // internal（2026-10-12 设置页 P3a）：内嵌模式下宿主（设置页供应商栏）驱动选中。
        internal void SelectModelNode(string modelKey)
        {
            var row = _vm.Models.FirstOrDefault(r => r.Key == modelKey);
            if (row == null) return;
            _selectedKey = modelKey;
            _activeGroup = ModelGrouping.GroupKey(row.Model);
            ApplySelectionHighlight();
            LoadModel(row);
        }

        // 闂傚倸鍊搁崐椋庢閿熺姴纾婚柛鏇ㄥ瀬閸ヮ剚鐒肩€广儱瀛╅弲鐐烘⒑閹肩偛鍔橀柛鏂块叄閸┿垽寮崼鐔哄帗閻熸粍绮撳畷婊冾潩鏉堚晝鐓撴繝銏ｅ煐閸旓箓寮崒鐐寸厱婵炴垵宕弸銈夋煟閿濆牊鐝ǎ鍥э躬椤㈡洟鏁愰崱娆忓殥闂佽瀛╅崙褰掑垂閸洏鈧礁鈻庨幘鍐插祮闂侀潧绻掓慨鐑筋敇濞差亝鈷戦柛婵嗗琚梺鍛婃煥缁夊墎鍒掓繝姘闁哄倸鎼禍楣冩煕閿旇寮鹃柣鎺戝⒔閳ь剚顔栭崰鏍偉閻撳海鏆﹂柛娑橈功缁♀偓闂佹悶鍎滈崪浣剐ラ梻鍌欒兌缁垶鈥﹂崼銉ョ伋闁哄秲鍔庨悷褰掓煃瑜滈崜娆撴偩閻戣棄鎹舵い鎾寸☉娴滈箖鏌ㄥ┑鍡涱€楀褜鍨堕弻锝夋晲婢跺鍠氶梺鍝勬湰缁嬫垼鐏掗梺鍛婄箓鐎氀囧磻閹捐绠瑰ù锝呮憸閺?
        // 分组逻辑（GroupOrder / ModelGroupKey / NormalizeGroupKey / PresetGroupKey / NormalizeToken / GroupLabel / FirstPresetOfGroup）已抽取到 ModelGrouping，供 ModelPopupPanel 共用。

        // 闂傚倸鍊风粈渚€宕崸妤€鍌ㄦ繝濠傜墕绾惧鏌熼崜褏甯涢柣鎾冲暣閺屾稖绠涢幙鍐┬︽繛?闂傚倸鍊风粈渚€骞夐敓鐘虫櫔闂備胶顭堥敃銉╁箖閸屾凹鍤曢柡灞诲劚椤懘鏌ㄥ┑鍡楁殨婵顨婂娲捶椤撶偛濡洪梺鎼炲妿閹虫捇鈥﹂崶顒佹櫜濠㈣泛顑囬崢鐢告⒑鐠団€冲箺閻㈩垱甯楁穱濠冪鐎ｎ偆鍘搁柣蹇曞仩婵倝宕板鈧弻鈩冩媴閸濄儛褏鈧娲滈崗姗€濡撮埀顒傜磼閳ь剛绮堢粔宥nfig 闂?groupKey闂傚倸鍊烽悞锔锯偓绗涘懐鐭欓柟娆¤娲、鏇㈡晝閳ь剛绱掗埡鍛厪闊洤顑呴埀顒佹礋閹€愁潨閳ь剟寮?
        // 闂備浇宕甸崰鎰垝鎼淬垺娅犳俊銈呭暞閺嗘粓鏌ｉ幇顒備粵闁稿鐗楅妵鍕箛閳轰讲鍋撻弽顓炵獥闁糕剝绋掗悡鏇㈡煛閸ャ儱濡煎ù婊勭矒閺岋綀绠涢弴鐐寸亪闂佸搫琚崝宀勫煡婢跺ň鏋庨柟鐑樺焾濡喖姊绘担鐟邦嚋缂佽瀚板畷鎴︽倷閻㈢數鐒?Provider 闂?闂傚倷娴囧畷鐢稿窗閹扮増鍋￠柕澹偓閸嬫挸顫濋悡搴ｄ化闂侀€炲苯澧柣蹇斿哺閹囨偐閼碱剚娈鹃梺缁橆焾椤曆囧礃閳ь剟姊洪幐搴㈢；闁煎啿鐖艰棟濞寸厧鐡ㄩ悡鐔煎箹鏉堝墽绋婚柡鍡忔櫊閺岀喖鎼归锝呮殫闂佸吋妞芥禍璺侯嚕婵犳艾唯闁靛鍎辨禍鍫曟⒒娴ｄ警鐒鹃柡鍫墰閸犲﹤顓奸崨顏呯€洪悗鍏夊亾闁告洦鍏橀幏鍝勨攽閻愬弶顥為柛搴″暱閳诲秴鈻庨幋鐘碉紲闂佸憡顨堥崑娑㈡嚋瑜版帗鐓冮悹浣哥－閻瑩鏌涢妸銉モ挃缂侇喚鏁诲畷鐑筋敇閻橆偅锛?闂?濠电姷鏁搁崑鐐哄垂閸洖绠伴柟缁㈠枛绾惧鏌熼幆褏浜柛瀣崌瀹曞綊顢曢敐鍥у殥婵＄偑鍊栭崹鐢稿箠閹邦喗顫曢柣鎰嚟缁♀偓闂佹悶鍎洪悘娑㈠Ψ瑜夐崑鎾诲礂婢跺﹣澹曢梻浣告啞閸旀垿宕濆澶樻晩闁搞儺鍓氶悡鐔煎箹濞ｎ剙鈧倕顭囬幇鐗堢厽妞ゆ挆鍐╃亾缂備緡鍠栭…鐑藉箖閵忋倖鍋傛?other)闂?
        private UIElement BuildRightPanel()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.Background = RightBg;

            var titleRow = new Grid { Background = Brushes.Transparent };
            _statusHint = new TextBlock
            {
                // 内嵌态（2026-10-12 用户反馈定稿）：标题=供应商名，左对齐 15px——
                // 右侧留给 启用开关+移除（ZCode 供应商详情头部布局），取代原居中模式文字
                FontSize = _embedded ? 15 : 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                HorizontalAlignment = _embedded ? HorizontalAlignment.Left : HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = _embedded ? new Thickness(20, 0, 0, 0) : new Thickness()
            };
            titleRow.Children.Add(_statusHint);


            // 闂傚倸鍊风粈渚€骞夐敓鐘冲仭闁靛鏅涢崒銊╂煛瀹ュ骸浜炵紒鐘虫閺屾稓浠﹂崜褏鐓傞梺缁樼矌缁垱绌辨繝鍥ч柛灞剧煯婢规洟鏌ｉ悢鍝ョ煂濠⒀勵殜閹嫰顢涢悙闈涚ウ闂佸綊鍋婇崢鑲╂閻愮儤鐓欓梺顓ㄧ畱楠炴牠鏌涢悙宸Ш缂?
            // 内嵌模式：不建窗口按钮（宿主设置窗已有窗框）；标题行也不接管拖动。
            if (!_embedded)
            {
                var btnHost = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 0, 12, 0)
                };
                btnHost.Children.Add(BuildCaptionButton("─", false, () => CaptionMinimizeRequested?.Invoke()));
                _maxIcon = new TextBlock
                {
                    Text = "□",
                    FontSize = 11,
                    Foreground = TextPrimary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                btnHost.Children.Add(BuildCaptionButton(_maxIcon, false, () => CaptionMaximizeToggleRequested?.Invoke()));
                btnHost.Children.Add(BuildCaptionButton("✕", true, () => CloseRequested?.Invoke()));
                titleRow.Children.Add(btnHost);

                titleRow.MouseLeftButtonDown += (s, e) =>
                {
                    if (e.ChangedButton != MouseButton.Left) return;
                    var src = e.OriginalSource as DependencyObject;
                    while (src != null && !(src is Border b && b.Tag is string tag && tag == "btn"))
                        src = VisualTreeHelper.GetParent(src);
                    if (src != null) return;
                    if (e.ClickCount >= 2) CaptionMaximizeToggleRequested?.Invoke();
                    else CaptionDragRequested?.Invoke();
                    e.Handled = true;
                };
            }
            else
            {
                // 内嵌：标题行右侧 = 启用开关 + 移除供应商（2026-10-12 用户反馈：
                // 「删除模型」不该窝在【参数】区；启用开关从参数卡上移，参数分组整个取消）
                var headCtl = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 0, 14, 0)
                };
                headCtl.Children.Add(new TextBlock
                {
                    Text = Lang.T("modelEdit.enabled"),
                    FontSize = 11.5,
                    Foreground = TextTertiary,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                });
                _enabledSwitch = new FluentSwitch { VerticalAlignment = VerticalAlignment.Center };
                headCtl.Children.Add(_enabledSwitch);
                var removeBtn = new Button
                {
                    Content = "移除供应商",
                    Height = 24,
                    Padding = new Thickness(10, 0, 10, 0),
                    Margin = new Thickness(12, 0, 0, 0),
                    Background = Brushes.Transparent,
                    Foreground = DangerRed,
                    BorderBrush = DangerRed,
                    BorderThickness = new Thickness(1),
                    FontSize = 11.5,
                    Cursor = Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ApplyRoundedButtonChrome(removeBtn, new CornerRadius(6));
                removeBtn.Click += (s, e) => OnDeleteInline();
                headCtl.Children.Add(removeBtn);
                titleRow.Children.Add(headCtl);
            }

            Grid.SetRow(titleRow, 0);
            grid.Children.Add(titleRow);

            // 闂傚倸鍊风粈渚€骞夐敓鐘茬闁哄洢鍨圭粻鐘诲箹閹碱厾鍘涢柡浣革躬閺岀喖鎮ч崼鐔哄嚒缂備讲鍋撶€光偓閸曨剛鍘藉┑顔斤供閸擄箓宕甸悢铏圭＜闁归偊鍙庡▓鏇犵磼缂佹绠栫紒缁樼箞瀹曟﹢顢橀悜鍡橆棨婵?+ MaxWidth 闂傚倷娴囬褏鎹㈤幒妤€纾绘繛鎴欏灩缁犵姷鈧箍鍎遍ˇ浼村吹?
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, // overlay 滚动条不占布局宽（同 SettingsView）
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, // 内容约束到视口宽（探针实证 Hidden 会按无限宽测量致内容收缩）
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                CanContentScroll = false // 像素级线性滚动（true 是虚拟化列表的逻辑滚动，表单上表现为分页跳）
            };
            ApplySubtleScrollBarStyle(scroll, RightBg);

            // 卡片列统一宽度（与设置窗口共用 SettingsTheme.CardColumnWidth）。
            // 居中配方 = Center + MaxWidth + MinWidth 动态=min(scroll宽, 上限)：Center 单用会收缩到
            // 最宽表单行（各内容不同→卡片不同宽），Stretch+MaxWidth 在可用宽超上限时按左排列（偏左，
            // 用户截图实证）；MinWidth 把期望宽顶到可用宽/上限，窄窗口撑满、宽窗口封顶且严格居中。
            var centerWrap = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                MaxWidth = SettingsTheme.CardColumnWidth
            };
            scroll.SizeChanged += (s, e) =>
                centerWrap.MinWidth = Math.Min(e.NewSize.Width, SettingsTheme.CardColumnWidth);
            // LayoutUpdated 兜底：SizeChanged 依赖渲染步时序（同 SettingsView 注释），防抖后无布局循环
            scroll.LayoutUpdated += (s, e) =>
            {
                if (scroll.ActualWidth <= 0) return; // 零尺寸态不写 0（同 SettingsView 注释）
                double w = Math.Min(scroll.ActualWidth, SettingsTheme.CardColumnWidth);
                if (double.IsNaN(centerWrap.MinWidth) || Math.Abs(centerWrap.MinWidth - w) > 0.5)
                    centerWrap.MinWidth = w;
            };

            var content = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(32, 8, 32, 16)
            };
            centerWrap.Children.Add(content);

            _fieldsHost = new StackPanel();
            _fieldsHost.Children.Add(MakeGroupLabel(Lang.T("modelEdit.section.basic")));
            _fieldsHost.Children.Add(BuildBasicCard());
            _fieldsHost.Children.Add(MakeGroupLabel(Lang.T("modelEdit.section.connection")));
            _fieldsHost.Children.Add(BuildConnectionCard());
            _fieldsHost.Children.Add(MakeGroupLabel(Lang.T("modelEdit.modelIds")));
            _fieldsHost.Children.Add(BuildModelIdsCard());
            if (!_embedded)   // 参数分组仅弹窗态保留（内嵌态开关已上移标题行，2026-10-12）
            {
                _fieldsHost.Children.Add(MakeGroupLabel(Lang.T("modelEdit.section.params")));
                _fieldsHost.Children.Add(BuildParamsCard());
            }
            content.Children.Add(_fieldsHost);

            // 内嵌模式无页脚（D3 即时生效，ZCode 无保存按钮）；保存/编辑/删除按钮保持 null，
            // UpdateSaveButtonState/UpdateRightTitle/ApplyEditModeLock 均已判空。
            if (!_embedded)
                content.Children.Add(BuildFooterButtons());

            scroll.Content = centerWrap;
            Grid.SetRow(scroll, 1);
            grid.Children.Add(scroll);

            return grid;
        }

        private void UpdateRightTitle()
        {
            bool isEdit = !string.IsNullOrEmpty(_selectedKey);
            string mode = isEdit ? Lang.T("modelEdit.editTitle") : Lang.T("modelEdit.addTitle");
            string vendor = string.IsNullOrEmpty(_activeGroup) ? "" : ModelGrouping.Label(_activeGroup);
            _statusHint.Text = _embedded
                ? (string.IsNullOrEmpty(vendor) ? mode : vendor)   // 内嵌=供应商名（2026-10-12）
                : (string.IsNullOrEmpty(vendor) ? mode : $"{mode} - {vendor}");
            AppLogger.Info($"[TitleWrite] '{_statusHint.Text}'");
            // 闂傚倸鍊风粈渚€骞夐敍鍕殰闁绘劕顕粻楣冩煃瑜滈崜姘辨崲濞戙垹宸濇い鎾卞灩瀵澘螖閻橀潧浠﹂柛鏃€鐗曢銉╁礋椤栨氨鐤€濡炪倖鎸鹃崑娑㈠绩椤撶偐鏀介柣鎰▕閸ょ喎鈹戦鑺ュ唉妤犵偛锕獮鍥敊缁涘缍楁俊鐐€曠换鎰板箠韫囨洜绀婇柛銉墯閻撴瑩鎮楅悽娈跨劸濞存粌缍婇弻娑氣偓锝庡亝鐏忎即鏌熷畡鐗堝櫧缂侇喗鐟╅幊妤咁敍閿濆懏鏆梻?
            if (_deleteBtn != null) _deleteBtn.Visibility = isEdit ? Visibility.Visible : Visibility.Collapsed;
            // 加载收口：关掉加载窗口标志 + 停掉加载期间被程序化文本误触发的防抖（若已 armed）
            _providerFormLoading = false;
            if (_providerTimer != null) _providerTimer.Stop();
            // 编辑锁（2026-09-15）：编辑既有模型默认锁定字段区，点「编辑模型」解锁；新增不受影响。
            // UpdateRightTitle 只在各加载/切换入口调用，此处重置即"切换选中必重新解锁"。
            // _keepUnlockedOnce 例外已废（2026-09-16 用户定稿）：保存=编辑会话结束，重选即回锁定态。
            // 保存按钮的可用性由脏标记驱动（锁定+干净=禁用），不存在"再次保存命中禁用按钮"的场景。
            _formDirty = false; // 表单加载完成：清脏（保存按钮回灰；程序化填充的风暴在此统一清除）
            UpdateSaveButtonState();
            if (_keepUnlockedOnce)
            {
                _keepUnlockedOnce = false;
                _editModeUnlocked = true;
                ApplyEditModeLock(false);
            }
            else
            {
                _editModeUnlocked = false;
                ApplyEditModeLock(isEdit);
            }
        }

        private TextBlock MakeGroupLabel(string text) => new TextBlock
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimary,
            Margin = new Thickness(4, 10, 0, 6)
        };

        private Border MakeCard(StackPanel inner)
        {
            return new Border
            {
                Background = CardWhite,
                BorderBrush = InputBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(4),
                Margin = new Thickness(0, 0, 0, 4),
                Child = inner
            };
        }

        // 闂傚倸鍊风粈渚€宕崸妤€鍌ㄦ繝濠傜墕绾惧鏌熼崜褏甯涢柣鎾冲暣閺屾稖绠涢幙鍐┬︽繛?闂傚倸鍊烽懗鍓佹兜閸洖鐤炬繝闈涱儏绾惧潡鏌曢崼婵囧珔闁兼澘鐏濋湁闁稿繐鍚嬬紞鎴犵棯椤撴稑浜鹃梻鍌欑劍鐎笛呯矙閹寸姭鍋撳鐓庡⒋闁靛棗鍊圭换婵嗩潩椤撶姴寮虫繝鐢靛仦閸ㄥ爼鈥﹂崶銊︽珷闁哄洢鍨洪悡娆愩亜閺冨洤袚缂佲偓閸垻纾?+ 濠电姷鏁搁崑鐐哄箰閼姐倕鏋堢€广儱娲ㄩ惌娆撴煙鐎电鞋濠殿喗濞婇弻锛勪沪鐠囨彃濮庨梺姹囧€ら崳锝夊蓟濞戙垹鐓￠柛鈩冾殔缁犺崵绱撴担鎻掍壕闂佺硶鍓濈粙鎺楁偂閸愵喗鐓曢煫鍥ㄦ惄濡茬霉濠婂牏鐣烘慨濠冩そ瀹曟﹢骞撻幒鎴ｇ窡闂?
        private UIElement BuildBasicCard()
        {
            var sp = new StackPanel();
            _providerBox = new ComboBox
            {
                IsEditable = true,
                // 建议式下拉三件套（2026-09-15 用户实测「输入被自动退格+URL被直接填入」后定稿）：
                // StaysOpenOnEdit=true：输入期间下拉保持展开（默认 false 会随编辑收起，反复开合抖动）；
                // IsTextSearchEnabled=false：关闭按键前缀自动匹配——WPF 的 TextSearch 会把输入
                // 自动补全/自动选中到匹配项，恰好拼中即触发选中处理器把 URL 直接填入。
                // 供应商只认「点击 / 方向键+回车」的真实选择；键盘输入仅作过滤条件，永不选中。
                StaysOpenOnEdit = true,
                IsTextSearchEnabled = false,
                Height = InputHeight,
                FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            StyleComboBox(_providerBox);
            PopulateProviderCombo();
            _providerBox.SelectionChanged += ProviderCombo_SelectionChanged;
            // 供应商下拉锁已移除（2026-09-16 用户定稿：新增/编辑都要边输入边过滤+用户自选；
            // 旧锁只藏列表不拦文字——保存照样换组，只让目录建议在编辑态整体失效）。
            _providerBox.ToolTip = Lang.T("modelEdit.provider.hint");
            // 供应商行：内嵌态也显示（2026-10-12 就地添加定稿）——新建草稿要在此命名/选预设；
            // 既有条目改名 = 换组迁移（即时生效落盘后栏行自动归位）。Suggest 供应商流照常工作。
            sp.Children.Add(MakeFieldRow(Lang.T("modelEdit.provider"), _providerBox));

            _protocolBox = new ComboBox
            {
                Height = InputHeight,
                MinWidth = 240,
                FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            StyleComboBox(_protocolBox);
            _protocolBox.Items.Add(new ComboBoxItem { Content = "OpenAI 兼容 (/chat/completions)", Tag = "openai-compatible" });
            _protocolBox.Items.Add(new ComboBoxItem { Content = "Anthropic 原生 (/v1/messages)", Tag = "anthropic" });
            _protocolBox.Items.Add(new ComboBoxItem { Content = "OpenAI Responses (/v1/responses，联网搜索)", Tag = "responses" });
            _protocolBox.SelectedIndex = 0;
            _protocolBox.ToolTip = Lang.T("modelEdit.protocol.hint");
            sp.Children.Add(MakeFieldRow(Lang.T("modelEdit.protocol"), _protocolBox));
            return MakeCard(sp);
        }

        /// <summary>按协议标识符（openai-compatible/anthropic/responses）选中下拉项，未命中回退到第一项。</summary>
        private void SelectProtocol(string protocol)
        {
            if (string.IsNullOrEmpty(protocol)) protocol = "openai-compatible";
            for (int i = 0; i < _protocolBox.Items.Count; i++)
            {
                if (_protocolBox.Items[i] is ComboBoxItem ci && (ci.Tag as string) == protocol)
                { _protocolBox.SelectedIndex = i; return; }
            }
            _protocolBox.SelectedIndex = 0;
        }

        // 闂傚倸鍊风粈渚€宕崸妤€鍌ㄦ繝濠傜墕绾惧鏌熼崜褏甯涢柣鎾冲暣閺屾稖绠涢幙鍐┬︽繛?婵犵數濮烽。钘壩ｉ崨鏉戝瀭妞ゅ繐鐗嗛悞鍨亜閹哄棗浜剧紒鍓ц檸閸欏啴宕洪埀?ID 闂傚倸鍊风粈渚€骞夐敓鐘偓鍐箛椤旂瓔娼熼梺鍝勬川閸犳劕鈻嶉悩缁樼厸鐎广儱楠搁獮妤呮煛閸滀礁澧撮柡灞剧洴椤㈡洟鏁愰崶鈺冩殼闁荤偞姘ㄩ崰鏍ь潖閾忚瀚氶柍銉ュ暱楠炴劕鈹戦悙瀛樼稇婵炲樊鍙冩俊瀛樼瑹閳ь剟鐛€ｎ喗鏅滈柤鎭掑劜閻濐偊姊虹拠鑼闁稿鍠愮€靛ジ寮撮悢铏规嚌闂侀€炲苯澧柣?ID 闂傚倸鍊烽悞锕€顪冮崹顕呯劷闁秆勵殔缁€澶屸偓鍏夊亾闁告劧缂氬Ч妤呮⒑閼测斁鎷￠柛鎾寸〒婢规洘绂掔€ｎ偆鍘搁悗骞垮劚妤犲憡鏅舵导瀛樺仺妞ゆ牗纰嶉ˉ婊堟煃閽樺妯€妤犵偞锕㈤獮鍥ㄦ媴缁嬪灝顥庢繝鐢靛У椤旀牠宕归崡鐑嗘富濞寸姴顑呴弸浣衡偓骞垮劚濡娆㈤悙鐑樼厱闁斥晛鍙愰幋锕€鐤鹃柛褎顨嗛埛鎴︽煕閹邦厼绲婚悽顖樺姂閺?
        private UIElement BuildModelIdsCard()
        {
            var sp = new StackPanel();

            // 濠电姷顣槐鏇㈠磻閹达箑纾归柡鍥ュ灪閸嬪鈹戦崒婊庣劸缁炬儳娼￠弻鐔虹磼閵忕姵鐏嶉梺鍝勬媼閸撴岸骞堥妸銉庣喖宕崟顒佺槪缂傚倷鑳舵刊顓㈠垂閸洖钃熸繛鎴炃氶弸搴ㄦ煙闁箑鏋涙い顐庡洦鐓犻柛銊︾⊕濞呭﹪鏌＄仦鍓ф创濠碘剝鎮傛俊鐑筋敊閻撳骸顥嶉梻鍌欑婢瑰﹪鎮￠崼鐔侯洸闁绘劕鎼粻鏍归崗鍏肩稇閹喖姊洪幐搴㈢５闁稿鎹囬弻锝夋晝閳ь剟鈥﹀畡閭︽綎?
            var fetchRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 8, 12, 4) };
            _fetchBtn = MakeSmallButton(Lang.T("modelEdit.fetchModels"), true);
            _fetchBtn.Click += (s, e) => OnFetchModels();
            UpdateFetchButtonState(); // URL 为空即禁用（构建期 URL 必空；后续加载/输入由 TextChanged 驱动）
            fetchRow.Children.Add(_fetchBtn);
            sp.Children.Add(fetchRow);

            _modelIdStack = new StackPanel();
            sp.Children.Add(_modelIdStack);

            _modelIdError = new TextBlock
            {
                FontSize = 11,
                Foreground = DangerRed,
                Margin = new Thickness(16, 4, 16, 6),
                Visibility = Visibility.Collapsed
            };
            sp.Children.Add(_modelIdError);

            var addRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 12, 8) };
            var addBtn = MakeSmallButton(Lang.T("modelEdit.addModelId"), true);
            addBtn.Click += (s, e) => { AddModelIdRow(); FocusLastModelId(); };
            addRow.Children.Add(addBtn);
            sp.Children.Add(addRow);

            return MakeCard(sp);
        }

        private void AddModelIdRow(string id = "", string effort = "low", int contextTokens = 0)
        {
            // 行 = Grid 七列（模型ID 下拉为星号列）：窗口收窄时下拉收缩、行永不溢出。
            // 原 StackPanel 版在 1000 宽窗口下内容超出卡片行槽，行尾控件（删除按钮）内容被
            // 布局裁剪至不可见（2026-09-22 像素级实证，眼睛按钮同病理）。
            var row = new Grid
            {
                Margin = new Thickness(8, 6, 8, 6)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                                  // ID 标签
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });            // 模型ID 下拉（星号）
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                                  // 思考档
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                                  // 上下文标签
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                                  // 数值
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                                  // 单位
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                                  // 删除按钮

            // 婵犵數濮烽。钘壩ｉ崨鏉戝瀭妞ゅ繐鐗嗛悞鍨亜閹哄棗浜剧紒鍓ц檸閸欏啴宕洪埀?ID闂傚倸鍊烽悞锔锯偓绗涘懐鐭欓柟鐑橆殕閸ゅ矂鏌熺憴鍕濞存粌缍婇弻銈囧枈閸楃偛顫紒鎯у綖缁瑩寮婚垾鎰佸悑閹肩补鈧剚娼鹃梺姹囧焺閸ㄦ澘螞濡ゅ懎鐓″鑸靛姇缁犲鏌熸０浣侯槮闁告捁椴哥换婵嗏枔閸喚浠┑锛勫仩婵倖绌辨繝鍥х妞ゆ棁鍋愰敍婊冣攽椤旀枻渚涢柛鎾寸箞椤㈡瑦寰勯幇顓涙嫼閻熸粎澧楃敮妤€鈽夎閵囧嫰骞嬪┑鍥ф闂侀€涚┒閸旀垿宕洪敓鐘茬＜婵炴垶姘ㄨ倴闂傚倷娴囬～澶愬磿閹惰棄鐤柛顭戝櫘閸ゆ洟鏌熼幆鏉啃撻柣鎾卞劜缁绘盯骞嬮悘娲讳邯閵嗗啫鈻庨幋鐘碉紲闂佺偨鍎遍崯鍧楀汲閿濆洠鍋撶憴鍕┛缂傚秳绶氶妴浣糕槈濡攱鐎婚梺鐟邦嚟婵兘宕㈡ィ鍐╃厽閹兼番鍊ゅ鎰版煟閳╁啯绀堝ù婊勬倐椤㈡棃宕奸姀鐘点偊闂傚鍋勫ú锔剧矙閹达附鍎楁俊銈呮噺閻撴稓鈧鎼╅崰鏍疮閻楀牏顩锋慨妯垮煐閻撶喖鏌ｉ幇顒夊殶闁崇鍊濋弻娑㈠籍閳ь剟宕归崸妤€鏄ラ柍褜鍓氶妵鍕箳閸℃ぞ澹曟俊鐐€х€靛矂宕ｉ崘顔兼槬闁?
            var idLbl = MakeInlineLabel("ID");
            Grid.SetColumn(idLbl, 0);
            row.Children.Add(idLbl);

            var cb = new ComboBox
            {
                IsEditable = true,
                // 关闭按键前缀自动匹配（2026-09-16，与供应商框同款定稿）：默认候选已是富目录条目，
                // TextSearch 会把输入直接补全成第一个匹配项的完整 id 并触发选中处理器（连带自动填
                // 上下文）——表现为"没弹下拉而是直接填入一个匹配模型id"。选中回写不依赖此开关
                // （每项 TextSearch.SetText + OnSuggestSelectionChanged 显式回写双保险）。
                IsTextSearchEnabled = false,
                Height = InputHeight,
                MinWidth = 150,   // 星号列兜底最小宽（原 220：1000 宽窗口下挤爆行槽致行尾删除按钮被裁）
                Margin = new Thickness(5, 0, 0, 0),
                FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = Cursors.IBeam,
                StaysOpenOnEdit = false
            };
            StyleComboBox(cb);
            // 闂傚倸鍊风粈渚€骞夐敓鐘冲仭妞ゆ牜鍋涢崹鍌溾偓瑙勬礀濞诧箓锝為弴鐔翠簻闊洦鎸婚崳铏圭磽瀹ュ懏鍠橀柡宀€鍠愬蹇涘礈瑜忛弳鐘绘⒑閸涘﹥鐓熼柛搴ｆ暬瀵鈽夐姀鐘殿唺闂佺懓顕崕鎰涢妶鍛斀?TextBox 闂傚倸鍊风粈渚€骞栭銈囩煋闁圭虎鍠栨惔濠囨煠绾板崬澧い顐ｆ礋閺屻劑鎮㈤崫鍕戯綁鏌￠崪浣稿⒋闁哄本鐩、鏇㈠Χ閸涱喗婢戝┑鐐存尰閸╁啴宕戦幘鍨涘亾濞堝灝鏋涢柣鏍帶閻ｇ柉銇愰幒婵囨櫓闂佽鍨庨崨顔筋吘闂傚倸鍊烽悞锕€顪冮崹顕呯劷闁秆勵殔缁€澶屸偓鍏夊亾闁告洦鍋嗛悾鍝勨攽鎺抽崐鏇㈠箠鎼达絿鐭嗛柛鎰典簴閸嬫捇鐛崹顔煎闂佺懓鍟垮ù宄邦嚗婵犲洤閿ゆ俊銈勮兌閸欏棗鈹戦悙鏉戠仸妞ゎ厼鐗忛埀顒佺婢瑰棝骞夐幖浣哥骇闁圭楠搁ˇ鈺冪磽娴ｅ壊鍎忔い锔诲灦椤㈡ɑ绺界粙鍨獩濡炪倖鎸炬慨瀵告暜閹炬枼鏀介柣鎰綑閻忥附鎱ㄦ繝鍌ょ吋鐎规洜澧楅幆鏃堝Ω閵壯屽數闂備胶绮崹鍏兼叏閵堝纾婚柍鍝勬噺閻撳繐顭块懜寰楊亪鎮橀敐鍥╃＜闁逞屽墯瀵板嫭绻涢悙顒夋綌闂備浇顫夐崕宕囧椤撶偟鎽ユ繝鐢靛█濞佳囧磹瑜版帗鍋嬮柣妯垮皺閺嗭附銇勯幇鈺佺労闁告艾顑夐弻娑㈠焺閸愶缚绮堕梺鍛婄懄濡炰粙骞冨Δ鈧埢鎾诲垂椤旂晫浜愰梻浣侯焾椤戝棝骞戦崶顒€钃?
            // PART_EditableTextBox 的暗色化已由 StyleComboBox 统一处理（Loaded 后套模板），此处不重复。
            cb.Text = id ?? "";
            FillModelIdComboItems(cb);
            Grid.SetColumn(cb, 1);
            row.Children.Add(cb);
            _modelIdCombos.Add(cb);

            var eff = new ComboBox
            {
                Width = 72,
                Margin = new Thickness(5, 0, 0, 0),
                Height = InputHeight,
                FontSize = 12,
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
            StyleComboBox(eff);
            foreach (var k in EffortKeys)
                eff.Items.Add(EffortDisplay(k));
            // 未知/空值回落到「低」而非数组头（数组头现在是「关」，脏值不该显示成关）。
            var effIdx = Array.IndexOf(EffortKeys, effort);
            eff.SelectedIndex = effIdx >= 0 ? effIdx : Array.IndexOf(EffortKeys, "low");
            Grid.SetColumn(eff, 2);
            row.Children.Add(eff);
            _effortCombos.Add(eff);

            var ctxLbl = MakeInlineLabel("上下文");
            Grid.SetColumn(ctxLbl, 3);
            row.Children.Add(ctxLbl);
            SplitContextTokens(contextTokens, out var contextNum, out var contextUnit);

            var ctxNum = MakeTextBox();
            ctxNum.Width = 48;
            ctxNum.Margin = new Thickness(5, 0, 0, 0);
            ctxNum.FontSize = 12;
            ctxNum.VerticalContentAlignment = VerticalAlignment.Center;
            ctxNum.TextAlignment = TextAlignment.Right;
            ctxNum.Text = contextNum > 0 ? contextNum.ToString() : "";
            AttachNumericGuard(ctxNum, 1, 5000000);
            Grid.SetColumn(ctxNum, 4);
            row.Children.Add(ctxNum);
            _contextNumBoxes.Add(ctxNum);

            var ctxUnit = new ComboBox
            {
                Width = 42,
                Margin = new Thickness(4, 0, 0, 0),
                Height = InputHeight,
                FontSize = 12,
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
            StyleComboBox(ctxUnit);
            ctxUnit.Items.Add("");
            ctxUnit.Items.Add("K");
            ctxUnit.Items.Add("M");
            ctxUnit.SelectedItem = contextUnit;
            Grid.SetColumn(ctxUnit, 5);
            row.Children.Add(ctxUnit);
            _contextUnitCombos.Add(ctxUnit);

            var minusBtn = MakeIconButton("\u2212"); // 闂?
            minusBtn.Width = 24;
            minusBtn.Margin = new Thickness(4, 0, 0, 0);
            minusBtn.Click += (s, e) => RemoveModelIdRow(row);
            Grid.SetColumn(minusBtn, 6);
            row.Children.Add(minusBtn);

            _modelIdStack.Children.Add(row);
            AttachSuggest(row, cb, eff, ctxNum, ctxUnit);
            if (_embedded) HookInlineRow(cb, eff, ctxNum, ctxUnit);   // P4 行级即时生效
        }

        // 闂傚倸鍊烽懗鍫曘€佹繝鍌楁灃婵炴垯鍨洪弲婵嬫煏閸繍妲哥紒鈧崟顖涚叆闁绘柨鎼牎闂佹悶鍊栧濠氬焵椤掑倹鍤€閻庢凹鍘奸…鍨熼悡搴ｇ瓘闂佺鍕垫畷闁绘挾鍠栭弻鏇熺箾閸喖濮庡銈呮禋娴滎亪骞婂璺虹厸闁告侗鍠氶崢?id 濠电姷鏁告繛鈧繛浣冲泚鍥ㄧ鐎ｎ亞锛涙繝銏ｆ硾閺堫剙鐣烽崣澶嬪弿婵＄偠顕ф禍楣冩倵濞堝灝鏋涙い顓犲厴閻涱噣宕堕澶嬫櫆闂佸壊鍋呯换鍐偪閸岀偞鈷掑ù锝呮啞閸熺偤鏌ｉ悤浣哥仸鐎规洜鎳撻悾鐑藉炊椤垶缍楁俊鐐€曠换鎰板箠韫囨洜绀婇柛銉墯閻撴瑩鎮楀☉娆樼劷闁活厼鐭傞弻锝夋偄閸涘﹤纾抽梺鍝勭灱閸犲酣鎮鹃敓鐘崇劷闁挎柨褰ㄩ妸銉㈡斀闁绘劘灏欐晶娑㈡煕閵娿儳浠㈤柣锝囧厴楠炲洭顢栭懞銉р偓濠氭⒑閸︻叀妾搁柛銊у缁傚秹骞嗚閻斿棝鏌ら幖浣规锭濠殿喖鍊块弻?
        private TextBlock MakeInlineLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };
        }

        private static void SplitContextTokens(int tokens, out int num, out string unit)
            => ContextTokenFormat.Split(tokens, out num, out unit);

        private static int CombineContextTokens(int num, string unit)
            => ContextTokenFormat.Combine(num, unit);

        private void FillModelIdComboItems(ComboBox cb)
        {
            cb.Items.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // 候选分层（2026-09-16 用户定稿）：
            // ① 点过【获取模型列表】→ 以端点返回为准；② 否则供应商已定 → 目录中该供应商
            // 供应的模型；③ 兜底 → 预设目录（旧行为）。
            if (_fetchedModels.Count > 0)
            {
                // 拉取列表为准；目录命中的条目用富项展示（窗口/输出/价格/徽章/端点✓，2026-09-16 用户定稿）
                foreach (var m in _fetchedModels)
                {
                    if (string.IsNullOrWhiteSpace(m.Id) || !seen.Add(m.Id)) continue;
                    AddModelIdItem(cb, m.Id);
                }
                return;
            }
            var providerId = ResolveCurrentProviderId();
            if (providerId != null && ModelsDevCatalog.IsReady)
            {
                foreach (var m in ModelsDevCatalog.ProviderModels(providerId, 300))
                {
                    var id = string.IsNullOrEmpty(m.ShortId) ? m.Id : m.ShortId;
                    if (!string.IsNullOrEmpty(id) && seen.Add(id))
                        cb.Items.Add(BuildSuggestItem(new ModelSuggestion(id, m, true, false, false)));
                }
                if (seen.Count > 0) return;
            }
            var preset = ModelGrouping.FirstPresetOfGroup(_activeGroup);
            if (preset != null && preset.ModelCatalog != null)
            {
                foreach (var model in preset.ModelCatalog)
                {
                    if (!string.IsNullOrWhiteSpace(model.Id) && seen.Add(model.Id))
                        cb.Items.Add(model.Id);
                }
            }
        }

        // 闂傚倸鍊风粈渚€骞夐敍鍕殰闁跨喓濮寸紒鈺呮⒑椤掆偓缁夋挳鎷戦悢灏佹斀闁绘ê寮堕幖鎰磼閻橆喖鍔﹂柡灞界Х椤т線鏌涢幘璺烘瀻妞ゆ洩缍佸畷褰掝敃閵忋垻鐛梺璇插嚱缁茶棄螞閺冨倹顐芥慨姗嗗墰閺?ID 闂傚倷娴囧畷鐢稿磻閻愮數鐭欓柟杈鹃檮閸庢棃鏌ｉ幘宕囧哺闁哄妫冮弻鐔告綇閸撗呮殸缂佺偓宕橀～澶屾崲濞戙垹骞㈡俊顖濐嚙閻ㄦ垿姊虹粙娆惧剱闁规瓕顕ч銉╁礋椤栨氨鐤€闂佸疇顫夐崕铏閸撗€鍋撻獮鍨姎妞わ缚鍗冲鏌ヮ敆閸曨剛鍘卞銈嗗姦閸撴盯宕氶幍顔剧＜闁绘瑢鍋撻柛銊ョ埣瀵鈽夊Ο閿嬬€婚梺褰掑亰閸犳牠锝炶濮婃椽骞栭悙鎻掝瀴閻庡厜鍋撶紒瀣硶閺嗭附绻濋棃娑卞剱闁稿瀚板娲垂椤曞懎鍓伴梺閫炲苯澧伴柡浣割煼楠炲啴宕烽娑樹壕闁挎繂绨肩花濠氭煛閸℃瑥鏋涢柡灞稿墲閹峰懘妫冨☉鎺戜壕婵犻潧顑呴弸浣衡偓骞垮劚濞诧絽鈻介鍫熺厾婵炴潙顑嗗▍鍥煙閼碱剚鍤€闁宠鍨块幃娆戔偓娑櫭喊宥夋⒑绾懏鐝柛鏃€鐟╁畷娲倷閸濆嫬鍞ㄩ悷婊勭矒瀹曨垶宕ㄧ€涙鍘鹃梺缁樻尭妤犳悂銆傚畷鍥╃＝闁割偅绻嶉悡濂告煛鐏炲墽顬肩紒鐘崇〒閳ь剨缍嗘禍婊勬叏閺囥垺鈷戦柛婵嗗閸庡繘鏌涢悢鍛婄稇妞ゆ洩缍侀幃浠嬪礈閸欏娅屽┑鐘垫暩婵鈧凹鍣ｈ棟?
        /// <summary>拉取列表条目：目录命中→富项（完整信息+端点✓），未命中→纯 id 字符串。</summary>
        private void AddModelIdItem(ComboBox cb, string id)
        {
            if (ModelsDevCatalog.IsReady && ModelsDevCatalog.TryGetModel(id, out var m))
                cb.Items.Add(BuildSuggestItem(new ModelSuggestion(id, m, true, true, false)));
            else
                cb.Items.Add(id);
        }

        private void RefreshAllModelIdComboItems()
        {
            foreach (var cb in _modelIdCombos)
            {
                var cur = cb.Text;
                FillModelIdComboItems(cb);
                cb.Text = cur;
            }
        }

        private void RemoveModelIdRow(Grid row)
        {
            // 行序 = _modelIdStack 里 StackPanel（行）的序数。信息条（TextBlock）穿插在行之间，
            // 不能用 Children.IndexOf——含信息条会偏大，删平行列表(_modelIdCombos 等)时错位，
            // 导致删错的 combo 留在列表里、真删的行变成"非孤儿"而信息条残留（2026-09-15 实测）。
            int rowIdx = -1, seen = 0;
            foreach (var child in _modelIdStack.Children)
            {
                if (child is Grid)
                {
                    if (ReferenceEquals(child, row)) { rowIdx = seen; break; }
                    seen++;
                }
            }
            _modelIdStack.Children.Remove(row);
            if (rowIdx >= 0)
            {
                _modelIdCombos.RemoveAt(rowIdx);
                _effortCombos.RemoveAt(rowIdx);
                _contextNumBoxes.RemoveAt(rowIdx);
                _contextUnitCombos.RemoveAt(rowIdx);
            }
            PruneOrphanSuggestStates(); // 同步移除该行信息条+停其防抖 Timer
            if (_modelIdCombos.Count == 0)
                AddModelIdRow();
            if (_embedded) SaveRowsInline();   // P4：删行即存（含全删后的空草稿行重建，SaveRowsInline 跳过空 id）
        }

        private void FocusLastModelId()
        {
            if (_modelIdCombos.Count > 0)
            {
                _modelIdCombos[_modelIdCombos.Count - 1].Focus();
            }
        }

        // 闂傚倸鍊风粈渚€宕崸妤€鍌ㄦ繝濠傜墕绾惧鏌熼崜褏甯涢柣鎾冲暣閺屾稖绠涢幙鍐┬︽繛?闂傚倷绀侀幖顐λ囬锕€鐤炬繝闈涱儏绾惧鏌ｉ幇顒備粵闁哄棙绮撻弻鐔虹磼閵忕姵鐏堢紒缁㈠幐閸嬫捇姊绘担鐟邦嚋缂佸鍨归埀顒佸嚬閸撶喖濡撮崒娑氱瘈婵﹩鍘鹃崣鍡椻攽閻愭潙鐏﹂拑杈╃磼閻樺灚鐏碔 闂傚倷娴囬褔鏌婇敐鍜佺劷鐟滃秷鐏嬪┑鐘绘涧椤戝懐绮?+ 闂傚倸鍊峰ù鍥綖婢跺顩插ù鐘差儏绾惧潡寮堕崼顐簴濞存粏顫夌换娑㈠箣濞嗗繒浠奸梺鍦嚀閻栧ジ寮婚埄鍐ㄧ窞閻庯綆浜堕崵瀣磽娴ｇ懓绲绘い顓犲厴瀵濡搁妷銏☆潔濠殿喗顨呭Λ娆忕摥闂傚倷娴囬妴鈧柛瀣崌閺屾洝绠涚€ｎ亖鍋撻弴銏″亗婵せ鍋撻柡?
        private UIElement BuildConnectionCard()
        {
            var sp = new StackPanel();

            // Grid 三列（2026-09-22）：[标签90][星号][36尾垫] 与 MakeFieldRow 完全同构——密钥框与
            // 供应商/协议/接口地址框左缘、长度、右缘完全一致。眼睛按钮叠放在密钥框右端内部
            // （密码框经典式），右缘=框右缘=模型ID行上下文单位右缘（都=行右缘−36），任何窗口宽度成立；
            // 星号列收缩永不溢出（StackPanel 固定宽版溢出行槽致眼睛被裁一半，像素级实证）。
            var keyRow = new Grid
            {
                Margin = new Thickness(12, 4, 12, 8)
            };
            keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });                    // 标签
            keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });  // 密钥框（星号，眼睛叠加其右端）
            keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });                     // 尾垫（与字段行/模型ID行对齐基准）
            keyRow.Children.Add(new TextBlock
            {
                Text = Lang.T("modelEdit.apiKey"),
                FontSize = 12.5,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 90
            });

            _apiKeyBox = new TextBox
            {
                Height = InputHeight,
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = 12.5,
                Padding = new Thickness(8, 0, 38, 0) // 右侧让出眼睛区，密码点不会钻到图标底下
            };
            StyleTextBox(_apiKeyBox);
            _apiKeyBox.TextChanged += ApiKeyBox_TextChanged;
            Grid.SetColumn(_apiKeyBox, 1);
            keyRow.Children.Add(_apiKeyBox);

            _toggleKeyBtn = MakeIconButton(MakeEyeIcon(false));
            _toggleKeyBtn.Margin = new Thickness(0);
            _toggleKeyBtn.HorizontalAlignment = HorizontalAlignment.Right; // 叠在密钥框右端内部
            _toggleKeyBtn.VerticalAlignment = VerticalAlignment.Center;
            _toggleKeyBtn.Click += (s, e) =>
            {
                _apiKeyVisible = !_apiKeyVisible;
                RefreshApiKeyPresentation();
            };
            Grid.SetColumn(_toggleKeyBtn, 1); // 与密钥框同列叠加
            keyRow.Children.Add(_toggleKeyBtn);

            sp.Children.Add(keyRow);

            _baseUrlBox = MakeTextBox();
            _baseUrlBox.TextChanged += (s, e) => UpdateFetchButtonState();
            sp.Children.Add(MakeFieldRow(Lang.T("modelEdit.baseUrl"), _baseUrlBox));

            _baseUrlError = new TextBlock
            {
                FontSize = 11,
                Foreground = DangerRed,
                Margin = new Thickness(16, 0, 16, 4),
                Visibility = Visibility.Collapsed
            };
            sp.Children.Add(_baseUrlError);

            return MakeCard(sp);
        }

        // 闂傚倸鍊风粈渚€宕崸妤€鍌ㄦ繝濠傜墕绾惧鏌熼崜褏甯涢柣鎾冲暣閺屾稖绠涢幙鍐┬︽繛?闂傚倸鍊风粈渚€骞夐敓鐘冲仭闁靛鏅涚壕鍦喐閻楀牆绗掓慨瑙勭叀閺岋綁寮崒姘粯缂佺虎鍘搁崑鎾绘⒒娴ｇ懓顕滅紒瀣灩閳ь剚鍑归崜鐔煎Υ?闂傚倸鍊风粈渚€宕崸妤€鍌ㄦ繝濠傜墕绾惧鏌熼崜褏甯涢柣鎾冲暣閺屾稖绠涢幙鍐┬︽繛?
        private UIElement BuildParamsCard()
        {
            var sp = new StackPanel();

            var enableRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(12, 8, 12, 8)
            };
            enableRow.Children.Add(new TextBlock
            {
                Text = Lang.T("modelEdit.enabled"),
                FontSize = 12.5,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 90
            });
            _enabledSwitch = new FluentSwitch { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
            enableRow.Children.Add(_enabledSwitch);
            sp.Children.Add(enableRow);

            return MakeCard(sp);
        }

        /// <summary>内嵌态移除当前供应商：确认后整行删除（承载键所属供应商行的全部条目，
        /// 只删承载键会换下一条继续顶着行——多条目行表现为"删不掉"）；激活回退由
        /// PickActiveAfterRemoval 承担；栏由 CollectionChanged 联动刷新。</summary>
        private void OnDeleteInline()
        {
            if (string.IsNullOrEmpty(_selectedKey)) return;
            var r = System.Windows.MessageBox.Show(
                "确定移除此供应商及其全部模型？",
                Lang.T("settings.title"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r != MessageBoxResult.Yes) return;
            _vm.DeleteProviderOf(_selectedKey);
        }

        /// <summary>聚焦供应商命名框（就地添加入口用，2026-10-12）。</summary>
        internal void FocusProviderBox()
        {
            try
            {
                _providerBox?.Focus();
                // 可编辑 ComboBox 的文本在选择模板内（PART_EditableTextBox），全选便于直接键入覆盖
                if (_providerBox?.Template?.FindName("PART_EditableTextBox", _providerBox) is TextBox tb)
                    tb.SelectAll();
            }
            catch { }
        }

        // 闂傚倸鍊风粈渚€宕崸妤€鍌ㄦ繝濠傜墕绾惧鏌熼崜褏甯涢柣鎾冲暣閺屾稖绠涢幙鍐┬︽繛?闂傚倷绀佸﹢閬嶅储瑜旈幃娲Ω閵夊啯妞介幃銏ゆ偂鎼达綇绱甸梻浣告贡閾忓酣宕伴弽顐や笉闁哄顑欓悢鍡涙煠閹间焦娑у┑顔肩墦閹绠涢妷褏鏆ら梺鍝勮閸斿矂鍩ユ径濞㈢喖鎮℃惔顔芥瘒闂傚倷鐒﹂幃鍫曞礉瀹€鈧槐鐐寸節閸屻倖缍庢繛瀵稿Т椤戝懎娲块梻浣稿閸嬪懐鎹㈤崒鐐村€堕柨鐔哄У閸?+ 闂傚倸鍊风粈渚€骞夐敓鐘冲仭闁挎洖鍊归崑瀣繆閵堝懎鏆熼柣?濠电姷鏁搁崕鎴犲緤閽樺娲晜閻愵剙搴婇梺绋跨灱閸嬬偤宕戦妶澶嬬厪濠电倯鍐仼妞ゅ繑鎮傚娲传閸曞灚效闂佹悶鍔庨弫鍝ュ垝閸喓鐟归柍褜鍓熷濠氬Ω閵夈垺顫嶅┑顔筋殔濡瑩顢撻崱娆戠＝濞达絼绮欓崫铏圭磼鐠囪尙澧︽?Grid 闂傚倷鐒﹂惇褰掑春閸曨垰鍨傚ù鍏兼綑閻ゎ喗銇勯幇鍫曟闁?闂傚倸鍊风粈渚€宕崸妤€鍌ㄦ繝濠傜墕绾惧鏌熼崜褏甯涢柣鎾冲暣閺屾稖绠涢幙鍐┬︽繛?
        private Button _deleteBtn;
        private UIElement BuildFooterButtons()
        {
            var grid = new Grid { Margin = new Thickness(0, 18, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // 闂傚倸鍊风粈渚€骞夐敍鍕殰闁绘劕顕粻楣冩煃瑜滈崜姘辨崲濞戙垹宸濇い鎾卞灩瀵即姊烘潪鎵槮缂佸鎳撻悾鐑芥偂鎼搭喚鍙嗛梺鍛婁緱閸ㄦ娊宕㈤幒鏃傜＝闁稿本鑹鹃埀顒佹倐瀹曟劘銇愰幒鎾充罕闂佺粯鍔曢悘姘额敃閼恒儯浜滈柟鏉垮閻ｈ京绱掗悩鍐茬仴闂囧鏌ㄥ┑鍡欏⒈婵炲吋鍔欓弻宥囩磼濡儵鎷荤紓浣介哺鐢繝宕洪埀顒併亜閹烘垵顏柛瀣墵閹鎮藉▓璺ㄥ姼闂佸吋婢樺锟犲蓟閿濆鍋愰柛鎰絻椤秴鈹戦悙鎻掓倯闁荤噦濡囩划娆愮節閸涱垳鏉搁梺鍝勫暙閸婂骞婂┑瀣仭婵犲﹤瀚粻妯讳繆?
            var left = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left
            };

            // 「编辑模型」：编辑态显示，点击解锁字段区（新增模型不显示不受影响）
            _editBtn = new Button
            {
                Content = Lang.T("modelEdit.editModel"),
                Height = 34,
                MinWidth = 92,
                Margin = new Thickness(0, 0, 10, 0),
                Background = AccentBrush,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            ApplyRoundedButtonChrome(_editBtn, new CornerRadius(8));
            _editBtn.Click += (s, e) => OnEditButtonClicked();
            left.Children.Add(_editBtn);

            _deleteBtn = new Button
            {
                Content = Lang.T("modelEdit.deleteModel"),
                Height = 34,
                MinWidth = 92,
                Background = InputBg,
                Foreground = DangerRed,
                BorderBrush = DangerRed,
                BorderThickness = new Thickness(1),
                FontSize = 13,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            ApplyRoundedButtonChrome(_deleteBtn, new CornerRadius(8));
            _deleteBtn.Click += (s, e) => OnDelete();
            left.Children.Add(_deleteBtn);
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            // 闂傚倸鍊风粈渚€骞夐敓鐘冲仭闁挎洖鍊归崑瀣繆閵堝懎鏆熼柣?+ 濠电姷鏁搁崕鎴犲緤閽樺娲晜閻愵剙搴婇梺绋跨灱閸嬬偤宕戦妶澶嬬厪濠电偟鍋撳▍鍡涙煛閸滀礁澧撮柡灞剧洴椤㈡洟顢楅崒姘厒闂備焦鎮堕崝鎴炵閸洖钃熸繛鎴炃氶弸搴ㄧ叓閸ャ劍灏紒妤婂弮濮婃椽宕崟顒€娅ｉ梺缁樼墪閵堢顕?
            var right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var cancelBtn = new Button
            {
                Content = Lang.T("modelEdit.cancel"),
                Height = 34,
                MinWidth = 92,
                Margin = new Thickness(0, 0, 10, 0),
                Background = InputBg,
                Foreground = TextPrimary,
                BorderBrush = InputBorder,
                BorderThickness = new Thickness(1),
                FontSize = 13,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            ApplyRoundedButtonChrome(cancelBtn, new CornerRadius(8));
            cancelBtn.Click += (s, e) => CloseRequested?.Invoke();
            right.Children.Add(cancelBtn);

            _saveBtn = new Button
            {
                Content = Lang.T("modelEdit.save"),
                Height = 34,
                MinWidth = 92,
                Background = AccentBrush,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            ApplyRoundedButtonChrome(_saveBtn, new CornerRadius(8));
            _saveBtn.Click += (s, e) => OnSave();
            right.Children.Add(_saveBtn);

            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            return grid;
        }

        // 闂傚倸鍊风粈浣哄椤撱垹纾块柕鍫濐槸缁€澶愮叓閸ャ劎鈽夐柣銈夌畺閺岋紕浠︾拠鎻掑闂佺粯鎸婚惄顖炲蓟閻斿吋鍤嬫い鎺嗗亾濠德ゅГ缁绘盯宕ㄩ鍓х厜闂佸搫鑻粔褰掑箖濠婂吘鐔煎传閸曞灚缍傞梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩?
        //  闂傚倸鍊风粈渚€骞夐垾鎰佹綎缂備焦蓱閸欏繘鏌熼锝囦汗鐟滅増甯掗悙濠冦亜閹哄秶鍔嶆繛鍛墪閳规垿顢欓弬銈勭返闂佸憡眉缁瑩骞冮敓鐘茬劦妞ゆ帊鑳剁弧鈧梺鍐茬殱閸嬫捇鏌涘☉鍗炲箳婵炲矈浜?/ 缂傚倸鍊搁崐鎼佸磹閹间礁纾圭憸鐗堝笚閸嬪鏌ｉ幇顒備粵妞ゆ劘濮ら妵鍕箛閸撲胶鏆犵紓?
        // 闂傚倸鍊风粈浣哄椤撱垹纾块柕鍫濐槸缁€澶愮叓閸ャ劎鈽夐柣銈夌畺閺岋紕浠︾拠鎻掑闂佺粯鎸婚惄顖炲蓟閻斿吋鍤嬫い鎺嗗亾濠德ゅГ缁绘盯宕ㄩ鍓х厜闂佸搫鑻粔褰掑箖濠婂吘鐔煎传閸曞灚缍傞梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩?

        // 闂傚倸鍊风粈渚€骞栭锕€纾归柣鐔煎亰閻斿棙鎱ㄥ璇蹭壕閻犱警鍨堕弻娑㈠箛闂堟稒鐏堥梺钘夊暟閸犳牠寮婚悢鍏肩劷闁挎洍鍋撳褜鍣ｉ弻銈夋偂鎼粹剝娈婚梺鍝勬湰閻╊垶骞冮姀銈嗙叆閻庯絽澧庡婵堢磽閸屾瑦绁板ù婊庡墯閺呰泛螖閸涱喗娅栭梺鍦濠㈡绮堢€ｎ偁浜滈柟浼存涧婢ф壆绱掔€ｎ亞绠婚柡宀嬬秮閹晠宕ｆ径濠備憾闂備胶顭堟绋跨暦椤掑嫷鏁婇煫鍥ㄧ☉闁卞洭鏌￠崶鈺佷户闁哄苯鐗撳铏瑰寲閺囩偛鈷夋繛鎾寸椤ㄥ懘婀侀梺鍝勬川閸嬫劕危閸儲鐓欓柛顭戝枛閺嗘洟姊洪褍鐏￠柕鍥у閺佹劙宕掑☉娆戝絿闂備胶鎳撻崲鏌ヮ敄婢跺﹦鏆︽繝濠傛－濡插ジ姊烘导娆戝埌鐎规洦鍓熼敐鐐参旈埀顒勫煡婢跺ň鏋庢俊顖滃帶婵吋淇婇悙顏勨偓鏍箰閹间讲鈧箑鐣￠幍顔芥?
        /// <summary>把预设配置填入右侧表单：供应商下拉选中预设项/左栏分组进入新增时触发。
        /// 2026-09-15 用户定稿：预设只带出 URL/协议/温度/MaxTokens——模型ID**不再自动填**
        /// （模型ID一律来自：端点拉取列表选择 / 输入目录过滤选择 / 手填）。</summary>
        private void ApplyPreset(ModelPresets.Preset preset)
        {
            if (preset == null) return;
            _baseUrlBox.Text = preset.BaseUrl ?? "";
            _temperatureValue = preset.Temperature;
            _maxTokensValue = preset.MaxTokens;
            SelectProtocol(string.IsNullOrEmpty(preset.Protocol) ? "openai-compatible" : preset.Protocol);
        }

        /// <summary>回填供应商下拉：命中预设分组选中对应项；自定义供应商以文本显示。程序化回填期间抑制 SelectionChanged（避免覆盖用户配置）。
        /// 项 Tag 有两种（预设=分组键string / 目录建议=CatalogProvider）——必须 is 判型，
        /// (string)Tag 硬转在目录项在场时抛 InvalidCastException（2026-09-16 实测：别名命中后
        /// 目录项留驻，左栏任何切换/新增点击在此崩溃被宿主吞掉，表现为点击无响应）。</summary>
        private void SetProviderValue(string providerKey)
        {
            _suppressProviderChange = true;
            try
            {
                ComboBoxItem match = null;
                if (!string.IsNullOrEmpty(providerKey))
                {
                    foreach (ComboBoxItem item in _providerBox.Items)
                    {
                        if (item.Tag is string tag && tag == providerKey) { match = item; break; }
                    }
                }
                if (match != null)
                {
                    _providerBox.SelectedItem = match;
                }
                else
                {
                    _providerBox.SelectedItem = null;
                    _providerBox.Text = string.IsNullOrEmpty(providerKey) ? "" : ModelGrouping.Label(providerKey);
                }
            }
            finally
            {
                _suppressProviderChange = false;
            }
        }

        /// <summary>填充预设供应商下拉项：按 ModelGrouping.Order 顺序，同分组只保留第一个预设。</summary>
        private void PopulateProviderCombo()
        {
            _providerBox.Items.Clear();
            var seen = new HashSet<string>();
            foreach (var p in ModelPresets.All.OrderBy(x =>
            {
                int i = Array.IndexOf(ModelGrouping.Order, ModelGrouping.PresetGroupKey(x));
                return i < 0 ? int.MaxValue : i;
            }))
            {
                var gk = ModelGrouping.PresetGroupKey(p);
                if (!seen.Add(gk)) continue;
                _providerBox.Items.Add(new ComboBoxItem { Content = p.DisplayName, Tag = gk });
            }
        }

        /// <summary>用户从下拉选中预设供应商（目录兜底路径）→ 自动填 URL/协议/温度/MaxTokens；模型ID不自动填。
        /// 显示名显式回写：供应商框已关 TextSearch（防输入自动选中），不依赖其回写路径；
        /// 回写包在 _updatingProviderSuggest 里——SelectedItem 守卫已删，避免程序化文本触发建议。</summary>
        private void ProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressProviderChange) return;
            if (_providerBox.SelectedItem is ComboBoxItem ci && ci.Tag is string gk)
            {
                if (ci.Content is string name)
                {
                    _updatingProviderSuggest = true;
                    try { _providerBox.Text = name; }
                    finally { _updatingProviderSuggest = false; }
                }
                ApplyPreset(ModelGrouping.FirstPresetOfGroup(gk));
            }
        }

        private void LoadNewForGroup(string groupKey)
        {
            _mergeKeys = null;
            _providerFormLoading = true; // 加载窗口：程序化文本不触发供应商建议（UpdateRightTitle 统一收口）
            _apiKeyChanged = false;
            _apiKeyVisible = false;
            _apiKeyValue = string.Empty;
            ClearModelIdRows();
            AddModelIdRow();

            var preset = ModelGrouping.FirstPresetOfGroup(groupKey);
            if (preset != null)
            {
                ApplyPreset(preset);
            }
            else
            {
                _baseUrlBox.Text = "";
                _temperatureValue = 0.3;
                _maxTokensValue = 4096;
                SelectProtocol("openai-compatible");
            }
            // 濠电姷鏁搁崑鐐哄箰閼姐倕鏋堢€广儱娲ㄩ惌娆撴煙鐎电鞋濠殿喗濞婇弻锛勪沪鐠囨彃濮庨梺姹囧€ら崳锝夊蓟濞戙垹鐓￠柛鈩冾殔缁犺崵绱撴担鐟板妞ゃ劌锕濠氭晲婢跺﹦鐤€濡炪倖甯掗崐缁橆殭濠碉紕鍋戦崐褏寰婂ú顏勭柧婵犻潧顑呯粻顖炴倵閿濆骸鏋涚紒鐘虫皑閹茬顓兼径瀣闂佸憡鍔﹂崰妤呮偂閺囥垺鐓熼柡鍐ㄧ墛閺佽鲸銇勯妷鈶╁亾閺傘儲鏂€闂佸疇妫勫Λ妤€顕ｉ鈧弻鐔碱敊閻ｅ本鍣梺鐟板级閹稿啿鐣烽悢纰辨晢濠㈣泛鐟╁┑鍡忔斀闁宠棄妫楁禍婵囩節閵忊槅鐒介柍褜鍓氶崙褰掑礈閻旂厧鏋侀柟鎵閸婄兘鏌涢…鎴濅簻闁绘繀鍗冲娲濞戣鲸肖闂佺閰ｆ禍鍫曞箠閻樿绀冩い鏃傛櫕閸橀亶姊虹紒妯活棃闁衡偓闁单澶婎煥閸喓鍘靛銈嗘婵倗绮堢€ｎ喗鐓涘ù锝呮憸瀛濋梺瀹犳椤︻垶锝炲┑瀣垫晞闁割煈鍠栭褔姊婚崒娆戠獢婵炰匠鍏炬稑螖閸涱喖鍓规繛鎾村焹閸嬫挾鈧娲熷褔鈥﹂妸鈺佸窛妞ゅ繐瀚竟鏇㈡煟閻斿摜鎳冮悗姘煎櫍閹繝顢涘鍛紲闂佺粯锕㈠褔寮稿☉妯锋斀闁斥晛鍟紞鎴炪亜閹剧偨鍋㈢€规洜鍘ч…鍧楊敂閸涱垳鐤勯梺鍝勭焿缂嶄線鐛崶顒夋晩闁芥ê顦伴悾顒勬⒒娴ｇ顥忛柣鎾崇墦瀹曞綊宕奸弴鐐电暫闂佽鍨庨埀顒勫几鎼淬劍鐓欓悗娑櫳戦埛鎰版煛閸涱垰浠辨慨濠冩そ楠炴劖鎯旈敐鍌涱潔闂備胶绮〃鍛村箠閹版澘绠查柕蹇曞濞尖晠鏌熼崗鍝ヮ槮濞存粎鍋撶换娑㈠箣閻戝棔鐥銈呯箰閻楀棛绮婚弽銊ょ箚闁靛牆鎳庨銉ッ瑰鍐Ш闁哄瞼鍠栭幃婊兾熼懡銈庢К婵犵數鍋涢悧鍛村础閹惰棄绠栨俊銈呭暞閸犲棝鏌涢弴銊ュ箻闁告瑦绻勭槐鎾存媴閸濆嫅銉╂煕閻樺磭澧电€?
            bool isPresetGroup = preset != null;
            SetProviderValue(isPresetGroup ? groupKey : "");
            RefreshApiKeyPresentation();
            _enabledSwitch.IsChecked = true;

            UpdateRightTitle();
        }

        // 缂傚倸鍊搁崐鎼佸磹閹间礁纾圭憸鐗堝笚閸嬪鏌ｉ幇顒備粵妞ゆ劘濮ら妵鍕箛閳轰胶鍔撮梺鍝ュ枎閹虫﹢寮婚悢铏圭＜婵☆垵娅ｉ鍌炴⒑閸︻厽娅曞┑鐐╁亾闂佸搫鏈惄顖炲极閸岀偛浼犻柛鏇ㄥ亽閻庢挳姊洪悡搴ｄ邯闁哄懐濞€瀵?
        /// <summary>把一条配置的模型 ID 列表（含各自 Effort/上下文参数）追加为表单行。</summary>
        private void AddModelIdRowsOf(ModelConfig m)
        {
            _inlineRowsLoading = true;   // 程序化填充闸：LoadGroupView 在 LoadModel 之后追加合并行（_providerFormLoading 已清）
            try
            {
            var allIds = (m.ModelIds != null && m.ModelIds.Count > 0)
                ? m.ModelIds
                : new List<string> { m.ModelId ?? "" };
            foreach (var mid in allIds)
            {
                var eff = (m.EffortLevels != null && !string.IsNullOrEmpty(mid) && m.EffortLevels.TryGetValue(mid, out var e))
                    ? e : (m.EffortLevel ?? "low");
                int contextTokens = (m.ContextWindows != null && !string.IsNullOrEmpty(mid) && m.ContextWindows.TryGetValue(mid, out var cw))
                    ? cw
                    : 0;
                AddModelIdRow(mid ?? "", eff, contextTokens);
            }
            }
            finally { _inlineRowsLoading = false; }
        }

        /// <summary>供应商视图：点击左栏分组后显示该供应商的模型及其资料。
        /// 单条配置直接进入编辑；同供应商多条配置（旧数据可能每个条目各带 BaseUrl）合并展示——
        /// 资料取第一条，模型行全部列出，保存时并入主配置并删除其余（每个供应商只有一份 BaseUrl/ApiKey）。</summary>
        private void LoadGroupView(string groupKey)
        {
            var rows = _vm.Models.Where(r => ModelGrouping.GroupKey(r.Model) == groupKey).ToList();
            if (rows.Count == 0)
            {
                LoadNewForGroup(groupKey);
                return;
            }
            _mergeKeys = rows.Count > 1 ? rows.Skip(1).Select(r => r.Key).ToList() : null;
            _selectedKey = rows[0].Key; // 供应商视图 = 编辑主配置（保存走 UpdateModel）
            _activeGroup = groupKey;
            LoadModel(rows[0]);
            if (_mergeKeys != null)
            {
                foreach (var row in rows.Skip(1))
                    AddModelIdRowsOf(row.Model);
            }
        }

        private void LoadModel(ModelRow row)
        {
            var m = row.Model;
            _mergeKeys = null; // 单配置编辑/新增路径无合并
            _providerFormLoading = true; // 加载窗口：程序化文本不触发供应商建议（UpdateRightTitle 统一收口）
            _apiKeyChanged = false;
            _apiKeyVisible = false;
            _apiKeyValue = m.ApiKey ?? string.Empty;
            // 闂傚倸鍊风粈渚€骞栭銈傚亾濮樼厧澧柡鍛板煐缁傛帞鈧綆鈧叏闄勯幈銊ノ熼幐搴ｃ€愰梺娲诲幗椤ㄥ﹪骞冨Δ鍛櫜閹煎瓨绻勯弳妤呮⒑缁嬫鍎嶉柛鏃€鍨垮濠氭晲婢跺á鈺呮煏婢跺牆鍔村ù鐘层偢閹宕烽褏鍔搁梺缁樼墱閸樠囨偩閻戠瓔鏁嶉柣鎰絻閼板灝鈹戞幊閸婃挾绮堟笟鈧崺鈧い鎺嶇閳绘洟鏌＄仦璇插闁宠棄顦埢搴ㄥ箳閹搭厽顥ら梻鍌欑閹诧繝宕烘繝鍕床婵犻潧顑呯粻姘扁偓鍏夊亾闁告洦鍊犻妸鈺傜厓闁告繂瀚埀顒傛嚀閳绘捇顢涢悙绮规嫼闂佸憡绻傜€氼剟顢旈埡渚囩唵鐟滃瞼鍒掑▎鎰箚?i18n 闂傚倸鍊风粈渚€骞栭銈囩煋闁哄鍤氬ú顏勎╅柍鍝勶攻閺呫垽姊虹紒妯虹伇濠殿喓鍊濆鏌ヮ敆閸曨剙鈧爼鏌ｉ幇鐗堟锭濞存粌澧介埀顒侇問閸犳骞戦崶顒€钃熼柨婵嗩樈閺佸洦绻濇繝鍌氭殭濠殿喓鍊濆娲箹閻愭祴鍋撻弽顐㈠灊閹兼番鍔岄悞鍨亜閹烘垵鏋ゆ繛鍏煎姍閺岋綁顢樿閺嬨倗绱掗纰辩吋闁诡喓鍨介幃鈩冩償閿濆孩孝濠电姷鏁搁崑娑樜涘Δ鍐╁床闁圭増婢樺Λ妯兼喐閺冨牆钃熼柍銉﹀墯閸氬顭跨捄渚剱闁哄棛濮撮埞鎴﹀煡閸℃浠╁銈忕畳娴滎剟宕?
            SetProviderValue(m.Provider);

            // 回填协议选择器
            SelectProtocol(string.IsNullOrEmpty(m.Protocol) ? "openai-compatible" : m.Protocol);

            ClearModelIdRows();
            AddModelIdRowsOf(m);
            if (_modelIdCombos.Count == 0) AddModelIdRow();

            _baseUrlBox.Text = m.BaseUrl ?? "";
            _temperatureValue = m.Temperature;
            _maxTokensValue = m.MaxTokens;
            _enabledSwitch.IsChecked = m.Enabled;

            // 闂傚倷娴囬褔鏌婇敐鍜佺劷鐟滃秷鐏嬪┑鐘绘涧椤戝懐绮婚悧鍫㈢瘈濠电姴鍊绘晶娑㈡煛閸滀礁澧柟渚垮妼铻ｅ鍓侇焾閹牆鈹戦敍鍕粧缂侇喗鐟ラ锝夊醇閺囩偤鍞堕梺缁樻椤ユ挻绂掗幖浣光拺闂侇偆鍋涢懟顖炲储閹间焦鐓熼柟铏瑰仧閻ｉ亶鎽堕敐鍜佺唵閻犻缚娅ｉ悘閬嶆煟椤撶偞顥㈤柡宀€鍠栭、姗€鎮㈠畡鐗堢秹闂?闂傚倸鍊风粈渚€骞栭锔藉亱婵犲﹤瀚々鍙夌節闂堟稒鐏╂繛宸簻闁裤倖淇婇妶鍌氫壕缂?闂傚倸鍊风欢姘焽瑜嶈灋婵°倕鍟伴惌鎾绘煛婢跺鐏╅柡鍡畵閺岋絽螖閳ь剟鎮ф繝鍐ㄥ灁閻庣數纭堕崑鎾荤嵁閸喖濮庣紓浣虹帛鐢偟鍒掗崼鐔风窞濠电偞甯掔紞濠囧箖閳哄懎鐭楀璺猴攻椤忥繝姊绘担鑺ャ€冪紒鈧笟鈧俊鍓佺矙鐠恒劍娈惧┑鐘绘涧椤戝懏鍎梻浣瑰濞插秹宕戦幘娣簻闁靛牆鎳忛崵鍥煛?
            RefreshApiKeyPresentation();
            _apiKeyBox.GotFocus -= ApiKeyBox_GotFocus;
            _apiKeyBox.GotFocus += ApiKeyBox_GotFocus;

            UpdateRightTitle();
        }

        private void ApiKeyBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (!_apiKeyVisible && _apiKeyBox.Text.Length > 0)
                _apiKeyBox.SelectAll();
        }

        private void ApiKeyBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_updatingApiKeyPresentation) return;

            _apiKeyChanged = true;
            _apiKeyValue = _apiKeyBox.Text ?? string.Empty;
        }

        private void RefreshApiKeyPresentation()
        {
            if (_apiKeyBox == null || _toggleKeyBtn == null) return;

            _updatingApiKeyPresentation = true;
            _apiKeyBox.Text = _apiKeyVisible ? _apiKeyValue : new string('*', _apiKeyValue.Length);
            _apiKeyBox.Foreground = _apiKeyVisible ? TextPrimary : TextSecondary;
            _apiKeyBox.CaretIndex = _apiKeyBox.Text.Length;
            _updatingApiKeyPresentation = false;

            _toggleKeyBtn.Content = MakeEyeIcon(_apiKeyVisible);
        }

        private void ClearModelIdRows()
        {
            _inlineRowsLoading = true;
            try
            {
            _modelIdStack.Children.Clear();
            _modelIdCombos.Clear();
            _effortCombos.Clear();
            _contextNumBoxes.Clear();
            _contextUnitCombos.Clear();
            PruneOrphanSuggestStates(); // 停掉全部孤儿防抖 Timer（Children.Clear 已带走信息条）
            }
            finally { _inlineRowsLoading = false; }
        }

        // 闂傚倸鍊风粈浣哄椤撱垹纾块柕鍫濐槸缁€澶愮叓閸ャ劎鈽夐柣銈夌畺閺岋紕浠︾拠鎻掑闂佺粯鎸婚惄顖炲蓟閻斿吋鍤嬫い鎺嗗亾濠德ゅГ缁绘盯宕ㄩ鍓х厜闂佸搫鑻粔褰掑箖濠婂吘鐔煎传閸曞灚缍傞梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩?
        //  濠电姷鏁搁崕鎴犲緤閽樺娲晜閻愵剙搴婇梺绋跨灱閸嬬偤宕?/ 闂傚倸鍊风粈渚€骞夐敍鍕殰闁绘劕顕粻楣冩煃瑜滈崜姘辨崲濞戙垹宸濇い鎾卞灩瀵即姊烘潪鎵槮缂佸鎳撻悾閿嬬附缁嬫娼婇梺鎸庣☉鐎氼剟宕甸柆宥嗏拻濞达絿鐡斿鎰瑰鈧划娆忕暦閺囥垹绠绘い鏃囨閸?vm CRUD闂?
        // 闂傚倸鍊风粈浣哄椤撱垹纾块柕鍫濐槸缁€澶愮叓閸ャ劎鈽夐柣銈夌畺閺岋紕浠︾拠鎻掑闂佺粯鎸婚惄顖炲蓟閻斿吋鍤嬫い鎺嗗亾濠德ゅГ缁绘盯宕ㄩ鍓х厜闂佸搫鑻粔褰掑箖濠婂吘鐔煎传閸曞灚缍傞梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩?

        private void OnSave()
        {
            _modelIdError.Visibility = Visibility.Collapsed;
            _baseUrlError.Visibility = Visibility.Collapsed;
            ClearErrorBorder(_baseUrlBox);

            var url = _baseUrlBox.Text.Trim();
            var ids = _modelIdCombos.Select(c => (c.Text ?? "").Trim()).Where(x => !string.IsNullOrEmpty(x)).ToList();

            bool ok = true;
            if (ids.Count == 0 && !url.Contains("11434"))
            {
                ShowInlineError(_modelIdError, Lang.T("modelEdit.validation.noModelId"));
                ok = false;
            }
            if (string.IsNullOrEmpty(url))
            {
                ShowInlineError(_baseUrlError, Lang.T("modelEdit.validation.noBaseUrl"));
                SetErrorBorder(_baseUrlBox);
                ok = false;
            }
            if (!ok) return;

            var effortLevels = new Dictionary<string, string>();
            var contextWindows = new Dictionary<string, int>();
            for (int i = 0; i < ids.Count; i++)
            {
                if (i < _effortCombos.Count)
                    effortLevels[ids[i]] = EffectiveEffortKeyAt(i, _effortCombos[i].SelectedIndex);
                if (i < _contextNumBoxes.Count)
                {
                    int contextNum = int.TryParse(_contextNumBoxes[i].Text, out var num) ? num : 0;
                    string contextUnit = i < _contextUnitCombos.Count ? (_contextUnitCombos[i].SelectedItem as string ?? string.Empty) : string.Empty;
                    int contextTokens = CombineContextTokens(contextNum, contextUnit);
                    if (contextTokens > 0)
                        contextWindows[ids[i]] = contextTokens;
                }
            }

            int maxTokens = _maxTokensValue > 0 ? _maxTokensValue : 4096;
            int fallbackContextWindow = contextWindows.Count > 0 ? contextWindows.Values.First() : 32768;

            var provider = string.IsNullOrWhiteSpace(_providerBox.Text) ? "" : ModelGrouping.NormalizeGroupKey(_providerBox.Text);
            var model = new ModelConfig
            {
                // 对齐 ZCode/OpenCode：模型无自定义名称，Name 自动取第一个模型 ID（仅作兜底，显示名一律用 ModelId）
                Name = ids.Count > 0 ? ids[0] : "Model",
                Provider = provider, // 闂傚倷娴囧畷鐢稿窗閹扮増鍋￠柕澹偓閸嬫挸顫濋悡搴ｄ化闂侀€炲苯澧柣蹇斿哺閹囨偐閼碱剚娈鹃梺缁橆焾椤曆囧礃閳ь剟姊洪幐搴㈢；闁煎啿鐖艰棟濞寸厧鐡ㄩ悡鐔肩叓閸ャ劍灏电紒鐘冲缁辨帞绱掑Ο鍝勵潚閻庤娲﹂崹鍫曠嵁濡偐纾兼俊顖滃帶瀵櫕淇婇悙顏勨偓鏍洪弽顬稑鈽夊杈╃劶闂佸憡甯╅弻鍗恜seek/anthropic...闂傚倸鍊烽悞锔锯偓绗涘懐鐭欓柟娆″眰鍔戦崺鈧い鎺戝€荤壕濂稿级閸稑濡跨紒鐘愁焽缁?闂?闂備浇宕甸崰鎰垝鎼淬垺娅犳俊銈呭暞閺嗘粓鏌涢妷顔煎闁绘帒鐏氶妵鍕箳閸℃ぞ澹曢梻浣规た閸樿櫣娆㈠顒傛殾闂傚牊渚楅悡銉╂煕濞戝彉绨诲ù婊堢畺閹嘲鈻庤箛鎿冧紑闂佺粯鎼╅崹宕囨閹烘鍋愰梻鍫熺⊕閻忓牊绻?
                ModelId = ids.Count > 0 ? ids[0] : "",
                ModelIds = ids.Count > 0 ? ids : new List<string> { "" },
                BaseUrl = url,
                Temperature = _temperatureValue,
                MaxTokens = maxTokens,
                ContextWindow = fallbackContextWindow,
                ContextWindows = contextWindows,
                EffortLevels = effortLevels,
                Enabled = _enabledSwitch.IsChecked == true,
                Protocol = (_protocolBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "openai-compatible"
            };

            bool isEdit = !string.IsNullOrEmpty(_selectedKey);
            if (isEdit)
            {
                // ApiKey 濠电姷鏁告繛鈧繛浣冲洤纾圭憸鐗堝笒閸ㄥ倿鏌涢敂璇插箰闁稿鎸鹃幉鎾礋椤愮喐鐏嗛梻浣芥〃缁€浣虹矓閹绢噯缍栨繝闈涙处缂嶅洭鏌嶉崫鍕偓鑸电閵忋倖鈷戦柛婵嗗濡叉悂鏌ｅΔ鈧敃顏勭暦瑜版帒閱囬柡鍥╁仧閸旓箑顪冮妶鍡楃伇婵炲娲熷畷婵嗩吋閸℃瑧鐦堥梺閫炲苯澧存い銏★耿婵偓闁绘﹢娼ч幗瀣⒒娴ｈ棄鍚归柛鐘冲姇椤灝螣濞嗙偓婢?闂?null闂傚倸鍊烽悞锔锯偓绗涘懐鐭欓柟瀛樼箰閼拌法绱掓径瀣暋ateModel 闂傚倸鍊烽懗鍫曞储瑜旈妴鍐╂償閵忋埄娲稿┑鐘诧工鐎氼參宕ｈ箛娑欑厓闁告繂瀚崳褰掓煟閹邦剨韬柡宀嬬秮楠炲洭顢涢敐鍛杺缂傚倸鍊哥粔鐢告偋閻樿钃?
                if (_apiKeyChanged)
                    model.ApiKey = _apiKeyValue;
                _vm.UpdateModel(_selectedKey, model);
                // 供应商视图合并：同供应商多条配置的模型行已并入主配置（模型 ID/参数按行收集），删除其余配置，
                // 使每个供应商只保留一份 BaseUrl/ApiKey/协议
                if (_mergeKeys != null)
                {
                    foreach (var k in _mergeKeys) _vm.DeleteModel(k);
                    _mergeKeys = null;
                }
            }
            else
            {
                model.ApiKey = _apiKeyValue;
                // 供应商中心化（方案B）：同供应商已有条目 → 并入其模型行，不再新建重复条目
                var mergeKey = FindKeyByProviderGroup(model);
                if (mergeKey != null)
                {
                    MergeIntoExistingProvider(mergeKey, model, _apiKeyChanged ? _apiKeyValue : null);
                    _dirty = true;
                    RebuildTree();
                    SelectModelNode(mergeKey); // 保存后随 UpdateRightTitle 回到锁定态（2026-09-16 用户定稿）
                    FlashHint(Lang.T("modelEdit.saved"));
                    return;
                }
                _vm.AddModel(model);
            }

            _dirty = true;
            RebuildTree();

            // 濠电姷鏁搁崕鎴犲緤閽樺娲晜閻愵剙搴婇梺绋跨灱閸嬬偤宕戦妶澶嬬厪濠电偟鍋撳▍鍛存偡濞嗘瑧鐣垫鐐寸墪鑿愭い鎺嗗亾濠碉紕鍏橀弻娑氣偓锝庡亝鐏忔壆鈧灚婢樼€氼厼顕ラ崟顒佸劅闁炽儱纾悾閬嶆⒒閸屾瑧顦﹂柟璇х磿閺侇喖螖閸涱喖鍓瑰銈嗘⒒閸嬫挸鐣烽崣澶嬪弿婵☆垵顕ч。鎶芥煕鐎ｎ偅灏柍钘夘槸閳诲骸螣閻撳骸楔濠电姷鏁搁崑娑㈡偋婵犲洤鍨傞柛顭戝櫘閸ゆ洟鏌涢锝嗙闁哄拋鍓熼弻娑㈠即閵娿儱顫梺缁樼◤閸庨潧顫忓ú顏勭閹艰揪绲哄Σ鍫ユ⒑缂佹﹩娈旂紒缁樺笒鍗遍柟浼村亰閺佸倿鏌涘☉鍗炴灓缂佸鐖煎娲偡闁箑娈堕梺绋款儐閸旀瑥鐣烽幋锕€绠婚悗娑櫭鎾翠繆閻愬樊鍎忔繛瀵稿厴椤㈡瑩寮崼鐔叉嫼閻熸粎澧楃敮妤€鈻嶅鍛＜闂婎剚褰冮埀顒侇殔鍗遍柟鎵閻掕偐鈧箍鍎遍幊蹇浰夊┑瀣拺闁告繂瀚峰Σ瑙勩亜閹寸偟鎳囩€殿喛鍩栫换婵嗩潩椤撶姴骞嶆俊鐐€栭崹鐓庘枖閺団懞鍥晝閸屾稓鍘遍梺闈涱焾閸庡磭绮婚懡銈傚亾鐟欏嫭绀冪€光偓閹间礁绠栫憸鏂跨暦婵傚憡鍋勯柛婵嗗缁楀矂姊婚崒娆戭槮闁圭⒈鍋婄瘬闁逞屽墰缁辨帗娼忛妸锔绢槬闁绘挶鍊曢湁闁绘挸娴烽幗鐘绘煛?
            // 闂傚倸鍊风粈渚€骞栭锕€纾归柣鐔煎亰閻斿棙鎱ㄥ璇蹭壕閻犱警鍨堕弻娑㈠箛闂堟稒鐏堥柣?_vm 闂?reload闂傚倸鍊烽悞锔锯偓绗涘懐鐭欓柟杈剧畱鐎氬銇勯幒鎴濐仾闁稿顑夐弻鐔虹磼閵忕姵鐏堢紓浣哄Т瀵爼濡甸崟顖氭闁硅鍔曢婊勭箾閹炬潙鐒归柛瀣尵閳ь剝顫夊ú鏍э耿闁秴鐒垫い鎺戯功缁夐潧霉濠婂嫮鐭掔€殿噮鍋婂畷濂稿即閻斿皝鍋撻悽鐢垫／妞ゆ挾鍋炴刊鍏肩箾閸忕厧濮囨い顓℃硶閹叉挳宕熼幆鎵冲亾鐠恒劉鍋撳▓鍨灓闁轰礁顭峰畷娲焵椤掍降浜滈柟鐑樺灥椤忊晜淇?key
            string key = isEdit ? _selectedKey : FindKeyByModel(model);
            // 保存后不设 _keepUnlockedOnce：保存=编辑会话结束，重选后随 UpdateRightTitle
            // 回到锁定态（按钮显示「编辑模型」；2026-09-16 用户定稿，推翻此前"保存后保持解锁"）
            if (key != null) SelectModelNode(key);
            else SelectGroupNode(_activeGroup);

            FlashHint(Lang.T("modelEdit.saved"));
        }

        // 闂傚倸鍊风粈渚€骞栭锕€纾归柣鐔煎亰閻斿棙鎱ㄥ璇蹭壕閻犱警鍨堕弻娑㈠箛闂堟稒鐏堥柣鐔哥懕缁犳捇鐛弽顬ュ酣顢楅埀顒勬倶閳哄倶浜滈柕澶涘缁犵偤鏌＄仦鍓ф创妤犵偞甯￠獮妯尖偓鐢殿焾閸ゆ帡姊绘担瑙勫仩闁告柨顑夊畷锟犲礃閼碱剚娈惧┑鈽嗗灥閵嗏偓闁哄閰ｉ悡顐﹀炊閵婏箑纰嶅┑顔款潐閻撯€愁潖?key闂傚倸鍊烽悞锔锯偓绗涘懐鐭欓柟瀛樼箰閼版寧淇婇幆褎濂杄rateKey 闂傚倸鍊搁崐椋庢閿熺姴纾婚柛娑卞帣閿濆绠抽柡鍐ｅ亾妞ゆ劘濮ら妵鍕箛閸洘顎嶉梺鍝勬媼閸撴岸骞堥妸銉建闁糕剝顨呴～顐︽⒑閸濄儱浜奸柛鏂跨焸濠€浣糕攽閻樿宸ラ柛鐔告尦瀹曪綁宕熼鍙ョ盎闂佸啿鎼崯鎵暜濞戞氨纾?model id 闂傚倸鍊烽悞锕傛儑瑜版帒绀夌€光偓閳ь剟鍩€椤掍礁鍤柛鎾跺枛楠炲棝宕橀鍛櫌闂佸憡娲﹂崑鍡浰?slug闂?
        private string FindKeyByModel(ModelConfig model)
        {
            var firstId = model.ModelIds != null && model.ModelIds.Count > 0 ? model.ModelIds[0] : model.ModelId;
            var baseKey = (firstId ?? model.Name ?? "model").ToLowerInvariant()
                .Replace(" ", "-").Replace(".", "-").Replace("/", "-");
            if (_vm.Models.Any(r => r.Key == baseKey)) return baseKey;
            // 闂備浇宕甸崰鎰垝韫囨稑鏄ラ柛銉墮閸ㄥ倻鎲搁悧鍫濈闁?baseKey-1
            var match = _vm.Models.FirstOrDefault(r => r.Key.StartsWith(baseKey + "-") || r.Key == baseKey);
            return match?.Key;
        }

        private void OnDelete()
        {
            if (string.IsNullOrEmpty(_selectedKey)) return;
            var row = _vm.Models.FirstOrDefault(r => r.Key == _selectedKey);
            var name = row?.Name ?? _selectedKey;
            if (System.Windows.MessageBox.Show(
                    Lang.T("modelEdit.deleteConfirm", name),
                    Lang.T("modelEdit.deleteModel"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            string gk = _activeGroup;
            _vm.DeleteModel(_selectedKey);
            _dirty = true;
            RebuildTree();

            // 闂傚倸鍊风粈渚€骞夐敍鍕殰闁绘劕顕粻楣冩煃瑜滈崜姘辨崲濞戙垹宸濇い鎾卞灩瀵即鎮楃憴鍕８闁稿孩鐓￠獮鍡涘籍閸偅鏅┑鐘诧工閹虫劕鐣风捄琛℃斀闁绘劕鐡ㄧ紞鎴︽煕濮橆剦鍎旈柡浣割儔濮婃椽宕ㄦ繛姘灴閹嫰顢涘杈ㄦ闂佸壊鍋呭ú姗€宕愰悜鑺ョ厵缂備焦锚缁椦囨煕濡娴柡宀嬬秮閹晠宕ｆ径濠備憾闂備胶顭堟绋跨暦椤掑嫷鏁婇煫鍥ㄧ☉闁卞洭鏌￠崶鈺佷户闁哄苯鐗撳铏瑰寲閺囩偛鈷夐柦鍐憾閺岋綁骞橀姘濠电姷鏁告慨顓㈠箯閸愵喖宸濇い鎾寸箖閸曞啴姊?
            SelectGroupNode(gk);
            FlashHint(Lang.T("modelEdit.deleted"));
        }

        // 濠电姷顣槐鏇㈠磻閹达箑纾归柡鍥ュ灪閸嬪鈹戦崒婊庣劸缁炬儳娼￠弻鐔虹磼閵忕姵鐏嶉梺绋垮椤ㄥ棝濡甸崟顖氱閻犺櫣鍎ら悗楣冩⒑娴兼瑧绉甸柛銊ョ埣瀵鎮㈤搹鍦紲濠碘槅鍨伴幖顐︼綖鎼淬劍鈷?
        private System.Windows.Threading.DispatcherTimer _hintTimer;
        private string _hintSavedTitle;
        private void FlashHint(string msg)
        {
            // 每次都重新捕获当前标题（旧实现只在首次捕获，恢复的是陈旧标题）
            _hintSavedTitle = _statusHint.Text;
            _statusHint.Text = msg;
            AppLogger.Info($"[FlashHint] show='{msg}' savedTitle='{_hintSavedTitle}'");
            _statusHint.Foreground = SettingsTheme.SuccessGreen;
            _hintTimer?.Stop();
            _hintTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) };
            _hintTimer.Tick += (s, e) =>
            {
                _hintTimer.Stop();
                _statusHint.Text = _hintSavedTitle;
                _statusHint.Foreground = TextPrimary;
            };
            _hintTimer.Start();
        }

        // 闂傚倸鍊风粈浣哄椤撱垹纾块柕鍫濐槸缁€澶愮叓閸ャ劎鈽夐柣銈夌畺閺岋紕浠︾拠鎻掑闂佺粯鎸婚惄顖炲蓟閻斿吋鍤嬫い鎺嗗亾濠德ゅГ缁绘盯宕ㄩ鍓х厜闂佸搫鑻粔褰掑箖濠婂吘鐔煎传閸曞灚缍傞梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩?
        //  闂傚倸鍊风粈渚€宕ョ€ｎ喖纾块柟鎯版鎼村﹪鏌ら懝鎵牚濞存粌缍婇弻娑㈠Ψ椤斿彞绮堕梺缁樻⒒閸樠囨倶瀹曞洠鍋撶憴鍕婵炶尙濞€瀹曟垿骞樼紒妯衡偓濠氭煢濡警妲烘い锔诲亜閳规垶骞婇柛濠冩礈閳ь剚鍝庨崝鎴﹀春閳ь剚銇勯幒鍡椾壕闂佸摜鍠愰幐鍐差嚕椤愩埄鍚嬪璺猴躬閸炶泛鈹戦悩缁樻锭婵炲眰鍊濋崺鈧い鎺戝€归弳顒勬煛?GET /models闂?
        // 闂傚倸鍊风粈浣哄椤撱垹纾块柕鍫濐槸缁€澶愮叓閸ャ劎鈽夐柣銈夌畺閺岋紕浠︾拠鎻掑闂佺粯鎸婚惄顖炲蓟閻斿吋鍤嬫い鎺嗗亾濠德ゅГ缁绘盯宕ㄩ鍓х厜闂佸搫鑻粔褰掑箖濠婂吘鐔煎传閸曞灚缍傞梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩?

        /// <summary>【获取模型列表】可用性（2026-09-15 用户定稿）：URL 为空即禁用——
        /// 没有正确 URL 就不可能拉到该端点的模型列表，禁用态 Tooltip 说明原因；
        /// 拉取进行中（_isFetching）同样保持禁用。</summary>
        private void UpdateFetchButtonState()
        {
            if (_fetchBtn == null) return;
            var canFetch = !_isFetching && !string.IsNullOrWhiteSpace(_baseUrlBox?.Text);
            _fetchBtn.IsEnabled = canFetch;
            _fetchBtn.ToolTip = canFetch ? null : Lang.T("modelEdit.fetch.needEndpoint");
        }

        private void OnFetchModels()
        {
            if (_isFetching) return;

            var baseUrl = _baseUrlBox.Text.Trim();
            var apiKey = _apiKeyValue;
            // 供应商名必须在 UI 线程上先取好——后台线程读 _providerBox.Text 会抛 WPF 跨线程异常
            var providerName = _providerBox?.Text?.Trim();

            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                ShowInlineError(_modelIdError, Lang.T("modelEdit.fetch.needEndpoint"));
                SetErrorBorder(_baseUrlBox);
                return;
            }

            _isFetching = true;
            _fetchBtn.Content = Lang.T("modelEdit.fetch.fetching");
            UpdateFetchButtonState();
            ClearErrorBorder(_baseUrlBox);
            _modelIdError.Visibility = Visibility.Collapsed;

            var thread = new Thread(() =>
            {
                List<FetchedModel> result = null;
                string errorKey = null;
                try { result = ModelFetcher.Fetch(providerName, baseUrl, apiKey); }
                catch (ModelFetchException mex) { errorKey = mex.Message; }
                catch (System.Exception ex)
                {
                    AppLogger.Warn($"Fetch models failed: {ex.Message}");
                    errorKey = ex.Message.Contains("timeout") || ex.Message.Contains("timed out") ? "timeout" : "failed";
                }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _isFetching = false;
                    UpdateFetchButtonState();
                    _fetchBtn.Content = Lang.T("modelEdit.fetchModels");

                    if (errorKey != null)
                    {
                        ShowInlineError(_modelIdError, FetchErrorText(errorKey));
                        return;
                    }
                    if (result == null || result.Count == 0)
                    {
                        ShowInlineError(_modelIdError, Lang.T("modelEdit.fetch.noModels"));
                        return;
                    }

                    _fetchedModels.Clear();
                    _fetchedModels.AddRange(result);
                    // 闂傚倸鍊风粈渚€骞夐敍鍕殰闁跨喓濮寸紒鈺呮⒑椤掆偓缁夋挳鎷戦悢灏佹斀闁绘ê寮堕幖鎰磼閻橆喖鍔﹂柡灞界Х椤т線鏌涢幘璺烘瀻妞ゆ洩缍佸畷褰掝敃閵忋垻鐛梺璇插嚱缁茶棄螞閺冨倹顐芥慨姗嗗墰閺?ID 闂傚倷娴囧畷鐢稿磻閻愮數鐭欓柟杈鹃檮閸庢棃鏌ｉ幘宕囧哺闁哄妫冮弻鐔告綇閸撗呮殸缂佺偓宕橀～澶屾崲濞戙垹骞㈡俊顖濐嚙閻ㄦ垿姊虹粙娆惧剱闁规瓕顕ч銉╁礋椤栨氨鐤€闂佸疇顫夐崕铏閸撗€鍋撻獮鍨姎妞わ缚鍗冲鏌ヮ敆閸曨剛鍘卞銈嗗姧缁插潡鎯屽畝鈧槐鎺楁偐鏉堚晝鐓撻梺鍝勭焿缂嶄線寮幇鏉垮耿婵炲棙鍔曞▍鎴︽⒒娴ｅ憡鍟為柛銊у枛瀹曟粌鈹戦崱鈺冨姺闂婎偄娲︾粙鎴犵不婵犳碍鐓曢柟閭﹀幖缁茬粯鎱ㄧ憴鍕弨婵﹥妞藉畷顐﹀礋椤愮喎浜剧紒瀣紩濞差亝鏅濋柍褜鍓熼弫鍐閳ユ剚鍤ら柣搴㈢⊕钃辨繛?
                    RefreshAllModelIdComboItems();
                }));
            }) { IsBackground = true };
            thread.Start();
        }

        private string FetchErrorText(string key)
        {
            string localized = Lang.T("modelEdit.fetch." + key);
            return localized == "modelEdit.fetch." + key
                ? Lang.T("modelEdit.fetch.failed")
                : localized;
        }

        private UIElement MakeFieldRow(string label, FrameworkElement input)
        {
            // Grid + 星号列（2026-09-22）：星号列自适应收缩永不溢出（StackPanel 固定宽版溢出行槽，
            // 行尾控件内容被布局裁剪，像素级实证）。三列结构与密钥行同构：[标签90][星号][36尾垫]，
            // 尾垫=模型ID行删除按钮列宽——四类输入框（供应商/协议/密钥/接口地址）左缘、长度、
            // 右缘完全一致，且右缘与模型ID行的上下文单位右缘对齐。
            var row = new Grid
            {
                Margin = new Thickness(12, 6, 12, 6)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 90
            });
            input.Margin = new Thickness(0);   // 显式清零：供应商下拉等创建处自带左边距会破坏四框左对齐
            input.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(input, 1);
            row.Children.Add(input);
            return row;
        }

        private TextBox MakeTextBox()
        {
            var tb = new TextBox
            {
                Height = InputHeight,
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = 12.5,
                Padding = new Thickness(8, 0, 8, 0)
            };
            StyleTextBox(tb);
            return tb;
        }

        private void StyleTextBox(TextBox tb)
        {
            tb.Background = InputBg;
            tb.BorderBrush = InputBorder;
            tb.BorderThickness = new Thickness(1);
            tb.Foreground = TextPrimary;   // 文字色跟随主题（默认 Black 在暗底上不可读）
            tb.CaretBrush = AccentBrush;
            tb.SelectionBrush = new SolidColorBrush(FluentPalette.AccentSoft);
            // 注意：不套自绘模板——之前为消除 chrome 白底套过 BuildTextBoxTemplate，
            // 但破坏了 TextBox 内容托管契约导致无法输入/显示。保持系统模板，仅设属性。
        }

        private void StyleComboBox(ComboBox cb)
        {
            cb.Background = InputBg;
            cb.BorderBrush = InputBorder;
            cb.Foreground = TextPrimary;   // 下拉框文字色跟随主题
            cb.BorderThickness = new Thickness(1);
            // 下拉项(ComboBoxItem)暗色样式：默认系统白底，暗黑下不可读。
            var itemStyle = new Style(typeof(ComboBoxItem));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, SettingsTheme.CardBg));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimary));
            itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 4, 8, 4)));
            itemStyle.Triggers.Add(new Trigger
            {
                Property = ComboBoxItem.IsMouseOverProperty,
                Value = true,
                Setters = { new Setter(Control.BackgroundProperty, SettingsTheme.HoverOverlay) }
            });
            itemStyle.Triggers.Add(new Trigger
            {
                Property = ComboBoxItem.IsSelectedProperty,
                Value = true,
                Setters = { new Setter(Control.BackgroundProperty, SettingsTheme.NavSelectedBg) }
            });
            cb.ItemContainerStyle = itemStyle;
            // 暗/亮模式：系统 ComboBox chrome 显示框与 Popup 是主题固定浅色，不碰模板，
            // 由 ComboThemeHelper 在 Loaded + DropDownOpened 时遍历可视化树改暗色（功能弹窗共用同一套）。
            ComboThemeHelper.Apply(cb);
            // 内部 PART_EditableTextBox(可编辑下拉框) 设属性消除 chrome 白底文字不可读。
            // Loaded 后模板已应用才能取到 PART。不套自绘模板（会破坏输入契约）。
            cb.Loaded += (s, e) =>
            {
                try
                {
                    if (cb.Template != null &&
                        cb.Template.FindName("PART_EditableTextBox", cb) is TextBox etb)
                    {
                        etb.Background = InputBg;
                        etb.Foreground = TextPrimary;
                        etb.BorderThickness = new Thickness(0);
                        etb.Padding = new Thickness(8, 0, 0, 0);
                        etb.CaretBrush = AccentBrush;
                        // 可编辑框 chrome 可见化（2026-10-12 用户反馈"ID 框没有箭头"二次修复）：
                        // Aero2 可编辑模板的文本 Border 通体白底无描边，右端 ▾ 贴白底不显眼——
                        // 给文本 Border 补 InputBg 底+InputBorder 描边（与不可编辑框灰底一致），
                        // 右缘让出 18px 箭头槽，▾ 与 chrome 灰底形成对比。

                    }
                }
                catch { }
            };
        }

        private Button MakeSmallButton(string text, bool isAdd)
        {
            var btn = new Button
            {
                Content = text,
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0),
                Background = Brushes.Transparent,
                Foreground = TextSecondary,
                BorderBrush = InputBorder,
                BorderThickness = new Thickness(1),
                FontSize = 12,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            ApplyRoundedButtonChrome(btn, new CornerRadius(7));
            return btn;
        }

        private Button MakeIconButton(object content)
        {
            var btn = new Button
            {
                Content = content,
                Width = 30,
                Height = InputHeight,
                Margin = new Thickness(6, 0, 0, 0),
                Background = Brushes.Transparent,
                Foreground = TextTertiary,
                BorderThickness = new Thickness(0),
                FontSize = 14,
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            ApplyRoundedButtonChrome(btn, new CornerRadius(7));
            return btn;
        }

        private FrameworkElement MakeEyeIcon(bool visible)
        {
            var outer = new Path
            {
                Data = Geometry.Parse("M1,8 C3.8,3.6 7,2 8,2 C9,2 12.2,3.6 15,8 C12.2,12.4 9,14 8,14 C7,14 3.8,12.4 1,8 Z"),
                Stroke = TextTertiary,
                StrokeThickness = 1.4,
                Fill = Brushes.Transparent,
                Stretch = Stretch.Fill,
                Width = 16,
                Height = 16
            };

            var pupil = new Ellipse
            {
                Width = 4,
                Height = 4,
                Fill = TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var host = new Grid { Width = 16, Height = 16 };
            host.Children.Add(outer);
            host.Children.Add(pupil);

            if (visible)
                return host;

            host.Children.Add(new Line
            {
                X1 = 3,
                Y1 = 13,
                X2 = 13,
                Y2 = 3,
                Stroke = TextTertiary,
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
            return host;
        }

        private void AttachNumericGuard(TextBox tb, int min, int max)
        {
            tb.PreviewTextInput += (s, e) =>
            {
                e.Handled = !e.Text.All(ch => char.IsDigit(ch));
            };
            tb.LostFocus += (s, e) =>
            {
                if (!int.TryParse(tb.Text, out int v) || v < min) tb.Text = min.ToString();
                else if (v > max) tb.Text = max.ToString();
            };
        }

        private static int ClampInt(int v, int min, int max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        private void ShowInlineError(TextBlock tb, string msg)
        {
            tb.Text = msg;
            tb.Visibility = Visibility.Visible;
        }

        private void SetErrorBorder(TextBox tb)
        {
            tb.BorderBrush = ErrorBorder;
            tb.ToolTip = Lang.T("modelEdit.validation.noBaseUrl");
        }

        private void ClearErrorBorder(TextBox tb)
        {
            tb.BorderBrush = InputBorder;
            tb.ToolTip = null;
        }

        private string EffortDisplay(string key)
        {
            string localized = key switch
            {
                "off" => Lang.T("modelEdit.effortOff"),
                "low" => Lang.T("modelEdit.effortLow"),
                "medium" => Lang.T("modelEdit.effortMed"),
                "high" => Lang.T("modelEdit.effortHigh"),
                "max" => Lang.T("modelEdit.effortMax"),
                _ => key
            };
            return localized == ("modelEdit.effort" + key) ? key : localized;
        }

        // 闂傚倸鍊风粈浣哄椤撱垹纾块柕鍫濐槸缁€澶愮叓閸ャ劎鈽夐柣銈夌畺閺岋紕浠︾拠鎻掑闂佺粯鎸婚惄顖炲蓟閻斿吋鍤嬫い鎺嗗亾濠德ゅГ缁绘盯宕ㄩ鍓х厜闂佸搫鑻粔褰掑箖濠婂吘鐔煎传閸曞灚缍傞梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩?
        //  闂傚倸鍊风粈渚€骞栭銈囩煋闁哄鍤氬ú顏嶆晣妞ゎ偒鍏橀崑鎾诲磼濞戞凹娴勯柣搴秵娴滄粓宕妸鈺傤棅妞ゆ劑鍨烘径鍕煛鐏炶濮傞柟顖欑劍缁绘繂顫濋娑欏?+ 闂傚倸鍊烽懗鍫曗€﹂崼銏″床闁归偊鍨禍鐟邦熆閼搁潧濮堟い銉ワ躬閺屽秹宕崟顒€娅ｉ梺鍛婂姀閸嬫捇鏌ｆ惔锝嗗殌閻庢凹鍘界粩鐔煎幢濞嗘劕鍘归梺閫炲苯澧存慨濠冩そ楠炴劖鎯旈敐鍌涱潔闂備胶绮〃鍛村箠閹邦喖鍨?SettingsView 濠电姷鏁搁崑鐐哄垂閸洖绠伴柟缁㈠枛绾惧鏌熼崜褏甯涢柣鎾跺█閺岋綁濡舵惔锛勪画閻熸粍濡搁崨顖滐紲?
        // 闂傚倸鍊风粈浣哄椤撱垹纾块柕鍫濐槸缁€澶愮叓閸ャ劎鈽夐柣銈夌畺閺岋紕浠︾拠鎻掑闂佺粯鎸婚惄顖炲蓟閻斿吋鍤嬫い鎺嗗亾濠德ゅГ缁绘盯宕ㄩ鍓х厜闂佸搫鑻粔褰掑箖濠婂吘鐔煎传閸曞灚缍傞梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩㈠鍜佺叆闁割偆鍠撻崢鎾绘⒑缂佹ê鐏﹂柨姘攽椤旂懓浜鹃梻鍌欑閹碱偊骞婅箛娑欏亗闁跨喓濮撮弰銉╂煥閻斿搫孝缂佺姵鐩弻鏇熺節韫囨稒顎嶉梺缁樼箖婵炲﹤顫忛崫鍕殾闁搞儜鍐瀱闂備礁鎲￠弻銊ф崲濡警鍤曢柡灞诲劚閽冪喖鏌曟径鍫濆姢闁告ɑ鎮傚铏规兜閸涱厾鍔烽梺鍛婃煥缁夋挳鍩?

        public event Action CaptionDragRequested;
        public event Action CaptionMinimizeRequested;
        public event Action CaptionMaximizeToggleRequested;

        private TextBlock _maxIcon;

        public void OnMaximizeChanged(bool maximized)
        {
            if (_maxIcon != null)
                _maxIcon.Text = maximized ? "\u25A2" : "\u25A1";
        }

        private Border BuildCaptionButton(string glyph, bool isClose, Action onClick)
        {
            var icon = new TextBlock
            {
                Text = glyph,
                FontSize = 11,
                Foreground = TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            return BuildCaptionButton(icon, isClose, onClick);
        }

        private Border BuildCaptionButton(TextBlock icon, bool isClose, Action onClick)
        {
            var normal = Brushes.Transparent;
            var hover = isClose
                ? SettingsTheme.CloseHoverBg
                : SettingsTheme.WindowBtnHover;
            var hoverFg = isClose ? Brushes.White : TextPrimary;

            var btn = new Border
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 4, 0),
                CornerRadius = new CornerRadius(11),
                Background = normal,
                Cursor = Cursors.Hand,
                Tag = "btn",
                VerticalAlignment = VerticalAlignment.Center,
                Child = icon
            };
            btn.MouseEnter += (s, e) => { btn.Background = hover; icon.Foreground = hoverFg; };
            btn.MouseLeave += (s, e) => { btn.Background = normal; icon.Foreground = TextPrimary; };
            btn.MouseLeftButtonDown += (s, e) => e.Handled = true;
            btn.MouseLeftButtonUp += (s, e) => onClick();
            return btn;
        }

        private static void ApplyRoundedButtonChrome(Button button, CornerRadius cornerRadius)
        {
            button.FocusVisualStyle = null;

            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty, new Binding(nameof(Control.Background))
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetBinding(Border.BorderBrushProperty, new Binding(nameof(Control.BorderBrush))
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetBinding(Border.BorderThicknessProperty, new Binding(nameof(Control.BorderThickness))
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetValue(Border.CornerRadiusProperty, cornerRadius);

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            presenter.SetBinding(MarginProperty, new Binding(nameof(Control.Padding))
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.AppendChild(presenter);

            // 禁用态视觉（2026-09-15 定案修复）：自定义模板原本不渲染禁用态——禁用按钮与启用
            // 外观完全一致，曾连续造成"点击编辑无效""保存没反应"两轮误判。加 IsEnabled=false
            // 触发器整体降至 40% 透明度，灰态一眼可辨。
            // 注意：触发器必须在赋给 button.Template 之前加——模板赋给控件后集合密封，
            // 后补会抛 InvalidOperationException（实测：窗体都打不开）。
            var template = new ControlTemplate(typeof(ButtonBase)) { VisualTree = border };
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.4));
            template.Triggers.Add(disabled);
            button.Template = template;
        }

        // macOS 濠电姷顣槐鏇㈠磻濞戙埄鏁勯柛娑卞灙閸嬫挸鈽夐幒鎾寸彋闂佽鍟崶褏顔愭繛杈剧到閸樻粓骞愰崟顖涒拺鐟滅増甯掓禍浼存煕閵娾晙鎲剧€殿喖鐖煎畷銊︾節閸曨厾妲囧┑鐘垫暩婵挳宕搹顐ょ彾婵☆垵銆€閺€鑺ャ亜閺冨浂娼愭繛鍛功閳ь剚顔栭崰鏍偉婵傜鏄ラ柕澶嗘櫅瀹告繃銇勯弽銊х煂鐎规洝娉涢埞鎴︻敊閽樺鐟茬紓浣割儐鐢繝鍨鹃敃鍌氶唶闁靛鍠楅弲锝嗙節閻㈤潧校闁煎綊绠栧畷娆撴偐鐟佷礁缍婇弫鎰板醇閻曚椒鍝楅梻浣规た閸樺ジ鏌婇敐澶婅摕闁靛鍎Σ鍫熶繆椤栨粌甯堕柍顏堜憾閺?1/2闂傚倸鍊烽悞锔锯偓绗涘懐鐭欓柟娆″眰鍔戦崺鈧い鎺戝€荤壕濂稿级閸稑濡跨紒鐘靛仦椤ㄣ儵鎮欓幓鎺撴濡炪們鍨洪〃濠囧春閳ь剚銇勯幒宥堝厡妞も晝鍏橀弻锝呂熷▎鎯ф闂佹椿鍘介〃鍡樼┍婵犲浂鏁嶆繛鍡樺俯閸斿懘姊洪崫銉ユ瀻缂佸缍婂濠氬Ω閵夈垺顫嶅┑鈽嗗灣閸樠囧焻闁秵鐓?2/3闂傚倸鍊烽悞锔锯偓绗涘懐鐭欓柟娆¤娲、娑㈡倷閺夋垶顓洪梻浣虹帛濮婂宕㈣缁牊寰勯幇顓犲幗濠碘槅鍨靛▍锝夋晬瀹ュ洨纾奸柣妯哄暱濞搭噣鏌＄仦璇插闁宠棄顦埢搴ㄥ箣椤撶姳绱橀梺璇叉捣閸嬶綁宕愰弽褜娓诲ù鐘差儏閽冪喖鏌涢埄鍐槈缂佺姴顭烽弻娑㈠箛椤撶偟绁锋繛瀵稿帶闁帮絽顫忕紒妯肩懝闁搞儜鍌滅泿缂傚倷鑳剁划顖炲垂闂堟稑绁梻浣侯攰閹活亞绮婚幋锝囩?
        // internal（2026-10-06）：McpServerDialog 管理器窗口复用（同源 overlay 滚动条样式）。
        internal static void ApplySubtleScrollBarStyle(ScrollViewer viewer, Brush panelBrush)
        {
            // 历史会话同款滚动条（2026-10-12 用户定稿）：样式统一收口 SettingsTheme
            // （panelBrush 旧参数弃用——滑块色不再随面板伪装隐形，固定半透明灰）
            SettingsTheme.ApplyHistoryScrollBarStyle(viewer);
        }

        private static Brush CloneBrush(Brush brush)
        {
            if (brush is SolidColorBrush solid)
            {
                var clone = new SolidColorBrush(solid.Color);
                clone.Freeze();
                return clone;
            }

            return brush;
        }

        private static Brush CreateScrollThumbActiveBrush(Brush panelBrush)
        {
            // 滚动条 thumb 跟随主题令牌（明亮派生深色 / 暗黑派生浅色），保证底色上可见。
            return SettingsTheme.ScrollThumb;
        }

        private static ControlTemplate BuildThumbTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            border.SetBinding(Border.BackgroundProperty, new Binding(nameof(Control.Background))
            { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            return new ControlTemplate(typeof(Thumb)) { VisualTree = border };
        }

        private static ControlTemplate BuildScrollBarTemplate()
        {
            const string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                                 "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' " +
                                 "TargetType='{x:Type ScrollBar}'>" +
                    "<Grid Width='{TemplateBinding Width}' SnapsToDevicePixels='True' Background='Transparent'>" +
                        "<Track x:Name='PART_Track' IsDirectionReversed='True' Focusable='False'>" +
                            "<Track.DecreaseRepeatButton>" +
                                "<RepeatButton Command='ScrollBar.PageUpCommand' IsHitTestVisible='False' " +
                                              "Focusable='False' Background='Transparent' BorderBrush='Transparent'/>" +
                            "</Track.DecreaseRepeatButton>" +
                            "<Track.Thumb>" +
                                "<Thumb HorizontalAlignment='Stretch' />" +
                            "</Track.Thumb>" +
                            "<Track.IncreaseRepeatButton>" +
                                "<RepeatButton Command='ScrollBar.PageDownCommand' IsHitTestVisible='False' " +
                                              "Focusable='False' Background='Transparent' BorderBrush='Transparent'/>" +
                            "</Track.IncreaseRepeatButton>" +
                        "</Track>" +
                    "</Grid>" +
                "</ControlTemplate>";

            return (ControlTemplate)XamlReader.Parse(xaml);
        }
    }
}
