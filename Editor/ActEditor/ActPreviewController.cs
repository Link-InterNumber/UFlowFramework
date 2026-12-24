using System;
using System.Collections.Generic;
using System.Globalization;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>Act 编辑器预览控制器的公开状态。State of the Act preview controller.</summary>
    public enum ActPreviewState
    {
        /// <summary>空闲（未开始、已停止或已自然播完）。Idle / stopped / naturally completed.</summary>
        Idle = 0,

        /// <summary>正在等待节点异步资源准备（加载中）。Waiting for async resource preparation.</summary>
        Preparing = 1,

        /// <summary>正在按真实编辑器时钟播放（EditMode 预览或 Play 模式隔离预览）。Playing.</summary>
        Playing = 2,

        /// <summary>已暂停（时间不推进，可 Seek/恢复）。Paused.</summary>
        Paused = 3,

        /// <summary>被阻塞：校验 Error，或运行/准备失败；须修正或停止。Blocked by validation/runtime error.</summary>
        Error = 4
    }

    /// <summary>预览事件日志的一条记录：事件键、相位、发生时间、是否由擦洗穿越产生等。One preview event-log entry.</summary>
    public readonly struct ActPreviewEventEntry
    {
        /// <summary>事件边界的时间轴时刻（秒）。Timeline time of the boundary in seconds.</summary>
        public float Time { get; }

        /// <summary>事件 key。Event key.</summary>
        public string Key { get; }

        /// <summary>Enter / Exit 相位。Phase of the boundary.</summary>
        public ActEventPhase Phase { get; }

        /// <summary>来源事件键节点 id。Source node id.</summary>
        public string NodeId { get; }

        /// <summary>是否由拖动播放头/擦洗穿越边界产生（false = 播放推进产生）。Whether produced by scrubbing across the boundary.</summary>
        public bool FromScrub { get; }

        /// <summary>反向擦洗越过（仅 FromScrub 时可能为 true）。Whether a scrub crossed the boundary backwards.</summary>
        public bool Reverse { get; }

        /// <summary>是否属于循环的第几轮（1 起；擦洗为 0）。1-based loop round (0 for scrub entries).</summary>
        public int Round { get; }

        public ActPreviewEventEntry(float time, string key, ActEventPhase phase, string nodeId, bool fromScrub, bool reverse, int round)
        {
            Time = time;
            Key = key;
            Phase = phase;
            NodeId = nodeId;
            FromScrub = fromScrub;
            Reverse = reverse;
            Round = round;
        }

        /// <summary>可读单行文案：「[0.20 s] ▶ hit-key · Enter · 播放 · 第 1 轮」。Human-readable line.</summary>
        public string FormatLine()
        {
            var time = Time.ToString("0.00", CultureInfo.InvariantCulture);
            var phase = Phase == ActEventPhase.Enter ? "Enter" : "Exit";
            if (FromScrub)
            {
                return "[" + time + " s] " + (Reverse ? "↶ 反向越过 " : "▶ 越过 ") + Key + " · " + phase + " · 擦洗";
            }

            return "[" + time + " s] ▶ " + Key + " · " + phase + " · 播放" + (Round > 1 ? " · 第 " + Round + " 轮" : string.Empty);
        }
    }

    /// <summary>
    /// Act 编辑器的隔离预览控制器：不依赖 VisualElement，可在 EditMode 测试。它负责：
    /// 建立/关闭独立的 Unity 预览场景（<see cref="ActPreviewScene"/>）与专用渲染相机；从工作场景对象或 Prefab 资产克隆到预览场景；
    /// 用 <see cref="ActRunner"/>（AutoUpdate=false，手动 Tick，EditMode 门控）驱动同一个纯 C# 求值内核（不复制语义）；
    /// 播放/暂停/停止/循环/速度/擦洗（静默 Seek + 按跨越边界记录事件日志）；校验门禁与编辑后安全重建；
    /// 以及 Play 模式隔离预览的交接（<see cref="ActPreviewHandoff"/> → <see cref="ActPreviewRuntimeHost"/>，真实运行时/物理场景）。
    /// </summary>
    /// <remarks>
    /// <para><b>隔离：</b>克隆只放在 Unity 预览场景里，源对象只被读取；所有写入（Transform/数值/Animator/AudioSource/…）都只发生在克隆上。
    /// 场景切换/关闭时销毁预览场景与克隆，工作场景 dirty 标志不变。</para>
    /// <para><b>EditMode 门控：</b>EditMode 会话使用 <see cref="ActRunner.EditModePreviewGate"/> = true：音效/特效/受力节点只校验、
    /// 不加载资源、不实例化/不播放/不施力；动画、Transform、数值（含叠加）、事件键照常真实执行；事件键通过 Runner 的
    /// <c>EventRaised</c> 观察钩子写入日志，不调用任何按 key 订阅的业务回调。</para>
    /// <para><b>事件日志：</b>播放推进跨越边界时由内核派发一次，记录一次；擦洗只对本次擦洗真正越过的边界记录（不重放 0..t 的全部历史）；
    /// 同一时刻反复 Tick/停留不重复记录；开始新一轮播放、停止、切换 Act/目标或刷新克隆会清空日志。</para>
    /// </remarks>
    public sealed class ActPreviewController : IDisposable
    {
        /// <summary>日志最多保留条数（超出丢弃最旧）。Maximum event-log entries kept.</summary>
        public const int MaxEventLogEntries = 200;

        /// <summary>速度允许范围（秒/秒）。Allowed speed range.</summary>
        public const float MinSpeed = 0.1f;
        public const float MaxSpeed = 8f;

        private const float Epsilon = 1e-4f;

        private readonly List<ActProblem> _problems = new List<ActProblem>();
        private readonly List<ActPreviewEventEntry> _events = new List<ActPreviewEventEntry>();

        // ---- 配置 / 源 ----
        private ActAsset _asset;
        private bool _transientAsset;
        private GameObject _source;
        private ActPreviewSourceKind _sourceKind = ActPreviewSourceKind.None;
        private IAssetLoader _injectedLoader;
        private string _lastAssetSignature;
        private bool _loop;
        private float _speed = 1f;

        // ---- 预览场景 / 克隆 ----
        private Scene _previewScene;
        private GameObject _root;
        private Camera _camera;
        private Light _light;
        private int _previewSceneHandle;
        private GameObject _clone;
        private ActRunner _runner;

        // ---- 会话状态 ----
        private ActPreviewState _state = ActPreviewState.Idle;
        private float _time;
        private bool _liveSession;
        private bool _needsCloneRestore;
        private bool _evaluationStarted;
        private bool _disposed;
        private bool _insidePlayCall;
        private string _errorReason;
        private string _lastActionMessage;

        // 待应用的时间（异步准备完成后 / 编辑重建时）：Seek 到该时间，并决定随后是否继续播放。
        private float? _pendingApplyTime;
        private bool _pendingResume;
        private float? _pendingScrubFrom;

        // ---- 事件日志 ----
        private int _logVersion;

        // ---- 渲染 ----
        private RenderTexture _renderTexture;
        private int _rtWidth;
        private int _rtHeight;
        private bool _renderDirty = true;

        // ---- Play 模式预览（Play 域） / 挂起 ----
        private bool _playDomain;
        private bool _suspendedForPlay;
        private bool _playPreviewRequested;
        private ActPreviewRuntimeHost _playHost;
        private bool _playHostFailed;
        private string _playError;
        private bool _playCompleted;
        private bool _playExitRequested;
        private bool _playAutoExit;
        private ActAsset _playTransientAsset;

        /// <summary>状态/时间/日志/校验变化时触发（播放时每个推进的时间步都会触发）。Raised when state/time/log/problems change.</summary>
        public event Action Changed;

        /// <summary>渲染纹理被重建（尺寸变化/重建）时触发，UI 需重新绑定 Image.image。Raised when the render texture is recreated.</summary>
        public event Action TextureChanged;

        // ------------------------------------------------------------------ 只读状态

        /// <summary>当前预览状态。Current state.</summary>
        public ActPreviewState State => _state;

        /// <summary>当前时间（秒，0..Duration）。Current preview time in seconds.</summary>
        public float Time => _playDomain ? (_playHost != null ? _playHost.CurrentTime : 0f) : _time;

        /// <summary>总时长（秒）：当前 Act 的 Duration；无 Act 为 0。Total duration in seconds.</summary>
        public float Duration
        {
            get
            {
                if (_playDomain)
                {
                    return _playHost != null ? _playHost.Runner.Duration : 0f;
                }

                return _asset == null ? 0f : _asset.Duration;
            }
        }

        /// <summary>当前循环设置。Loop setting.</summary>
        public bool Loop => _loop;

        /// <summary>当前速度设置。Speed setting.</summary>
        public float Speed => _speed;

        /// <summary>当前 Act（EditMode 预览或 Play 域交接恢复后的 Act）。The Act being previewed.</summary>
        public ActAsset Asset => _asset;

        /// <summary>当前预览源（工作场景对象或 Prefab 资产）；无目标时为 null。The preview source, or null.</summary>
        public GameObject Source => _source;

        /// <summary>预览源类型。Kind of the preview source.</summary>
        public ActPreviewSourceKind SourceKind => _sourceKind;

        /// <summary>预览场景里的克隆（含 <see cref="ActRunner"/>）；无克隆时为 null。Runtime clone inside the preview scene.</summary>
        public GameObject Clone => _clone;

        /// <summary>克隆上的 <see cref="ActRunner"/>（EditMode 预览）；无会话时为 null。</summary>
        public ActRunner Runner => _runner;

        /// <summary>预览用的独立 Unity 预览场景；无/已关闭时无效。The dedicated Unity preview scene.</summary>
        public Scene PreviewScene => _previewScene;

        /// <summary>预览场景句柄（无效为 0）。Preview scene handle, or 0.</summary>
        public int PreviewSceneHandle => _previewSceneHandle;

        /// <summary>预览相机（属于预览场景）。Preview render camera.</summary>
        public Camera PreviewCamera => _camera;

        /// <summary>预览渲染纹理（控制器的渲染视图数据源）；未创建时为 null。Render texture for the preview view.</summary>
        public RenderTexture Texture => _renderTexture;

        /// <summary>校验问题（以当前克隆为目标；无克隆时目标为 null 的 Act 级校验）。Current problems.</summary>
        public IReadOnlyList<ActProblem> Problems => _problems;

        /// <summary>预览事件日志（按发生顺序，最多 <see cref="MaxEventLogEntries"/> 条）。Visible preview event log.</summary>
        public IReadOnlyList<ActPreviewEventEntry> Events => _events;

        /// <summary>事件日志版本号；每变一次递增，UI 用它判断是否重建日志列表。Monotonic log version.</summary>
        public int LogVersion => _logVersion;

        /// <summary>是否已释放。Whether disposed.</summary>
        public bool IsDisposed => _disposed;

        /// <summary>是否处于 Play 模式预览的 Play 域宿主模式。Whether this controller runs in the Play-mode domain.</summary>
        public bool IsPlayDomain => _playDomain;

        /// <summary>是否因为进入 Play 模式而挂起（EditMode 域恢复时用）。Whether suspended for Play.</summary>
        public bool IsSuspendedForPlay => _suspendedForPlay;

        /// <summary>Play 模式预览是否由当前控制器真正启动（Play 域）。Whether the Play host was started here.</summary>
        public bool HasPlayHost => _playHost != null;

        /// <summary>Play 模式预览的宿主（Play 域）。The Play-mode runtime host.</summary>
        public ActPreviewRuntimeHost PlayHost => _playHost;

        /// <summary>Play 模式播完后自动退出 Play（默认 false，可由 UI 勾选）。Auto-exit Play mode after natural completion.</summary>
        public bool AutoExitPlayPreviewOnComplete
        {
            get => _playAutoExit;
            set => _playAutoExit = value;
        }

        /// <summary>最近一次被拒绝的操作原因（例如 Play 被门禁阻止）。Last rejected action reason.</summary>
        public string LastActionMessage => _lastActionMessage;

        /// <summary>最近一次运行/准备失败的可读原因；成功后清空。Last runtime/prepare error reason.</summary>
        public string ErrorReason => _errorReason;

        /// <summary>Play 模式预览启动失败的可读原因；无失败为 null。</summary>
        public string PlayError => _playError;

        /// <summary>Play 模式预览是否启动失败（Play 域）。Whether the Play host failed to start.</summary>
        public bool PlayHostFailed => _playHostFailed;

        /// <summary>本次进入 Play 是否由「Play 模式预览」按钮主动发起（false 表示只是普通 Play 时挂起预览）。</summary>
        public bool PlayPreviewRequested => _playPreviewRequested;

        /// <summary>Play 域是否在等待 Application.isPlaying 后启动隔离宿主。Whether Play-domain startup is still pending.</summary>
        public bool IsWaitingForPlayDomainStart => _playDomain && _playPreviewRequested && _playHost == null && !_playHostFailed;

        /// <summary>Play 模式预览是否已自然播完（非循环）。Whether the Play preview completed (non-loop).</summary>
        public bool PlayCompleted => _playCompleted;

        /// <summary>是否预览门禁通过（可以进行预览操作）。Whether the preview gate passes.</summary>
        public bool CanPreview => GateReason == null && !_disposed && !_playDomain;

        /// <summary>当前不能预览的原因；可预览时为 null。Reason the preview is blocked, or null.</summary>
        public string GateReason
        {
            get
            {
                if (_disposed)
                {
                    return "预览已关闭。";
                }

                if (_playDomain)
                {
                    if (_playHostFailed)
                    {
                        return "Play 模式预览启动失败：" + (_playError ?? "未知原因");
                    }

                    if (_playHost != null)
                    {
                        return null;
                    }

                    return _playPreviewRequested ? "正在进入 Play 模式预览…" : "已进入 Play 模式（预览已挂起；退出 Play 后恢复 EditMode 预览）。";
                }

                if (_asset == null)
                {
                    return "未打开 Act，无法预览。";
                }

                if (HasBlockingError(_problems))
                {
                    return ActEditorValidation.BuildBlockReason(_problems);
                }

                if (_clone == null || _source == null)
                {
                    return "未选择预览目标：在「预览目标」里选择当前工作场景的 GameObject 或 Prefab 资产。";
                }

                if (_state == ActPreviewState.Error && !string.IsNullOrEmpty(_errorReason))
                {
                    return _errorReason;
                }

                return null;
            }
        }

        /// <summary>
        /// 未选目标/未打开 Act/被阻塞时的引导文案；可操作时返回 null。
        /// Guidance text when the preview needs a target/Act or is blocked; null when ready.
        /// </summary>
        public string Guidance
        {
            get
            {
                if (_disposed)
                {
                    return null;
                }

                if (_playDomain)
                {
                    return _playHost == null && !_playHostFailed ? "正在进入 Play 模式预览…" : null;
                }

                if (_asset == null)
                {
                    return "未打开 Act：在左侧文件列表选择或新建 Act 后即可预览。";
                }

                if (HasBlockingError(_problems))
                {
                    return "✗ 预览已禁用：" + ActEditorValidation.BuildBlockReason(_problems);
                }

                if (_clone == null || _source == null)
                {
                    return "未选择预览目标：在「预览目标」选择当前工作场景的 GameObject 或 Prefab 资产。预览只克隆到隔离的 Act 预览场景，不会写入工作场景。";
                }

                if (_state == ActPreviewState.Error && !string.IsNullOrEmpty(_errorReason))
                {
                    return "✗ 预览失败：" + _errorReason;
                }

                return null;
            }
        }

        /// <summary>是否存在阻塞整条预览的 Error（结构/全局错误）。节点局部 Error 只跳过该节点，不阻塞。</summary>
        private static bool HasBlockingError(List<ActProblem> problems)
        {
            for (var i = 0; i < problems.Count; i++)
            {
                if (problems[i].BlocksPlayback)
                {
                    return true;
                }
            }

            return false;
        }

        // ------------------------------------------------------------------ 构造 / 场景

        /// <summary>创建 EditMode 预览控制器；构造后调用 <see cref="EnsurePreviewScene"/> 建立隔离预览场景（窗口 OnEnable 会立即调用）。</summary>
        public ActPreviewController()
        {
            _previewScene = default(Scene);
        }

        /// <summary>
        /// 建立隔离的 Unity 预览场景（名为「Act Preview」）、根、预览相机与灯光（若尚未建立）。不改变活动场景与已加载场景集合。
        /// 返回预览场景是否可用。
        /// </summary>
        public bool EnsurePreviewScene()
        {
            if (_disposed || _playDomain)
            {
                return false;
            }

            if (_previewScene.IsValid())
            {
                if (_camera == null)
                {
                    _camera = FindPreviewCamera(_previewScene);
                }

                return true;
            }

            try
            {
                _previewScene = ActPreviewScene.Create(out _root, out _camera, out _light);
                _previewSceneHandle = _previewScene.handle;
                _renderDirty = true;
                return _previewScene.IsValid();
            }
            catch (Exception exception)
            {
                _previewScene = default(Scene);
                _previewSceneHandle = 0;
                Debug.LogWarning("[ActPreviewController] 创建 Act 预览场景失败：" + exception.Message);
                return false;
            }
        }

        private static Camera FindPreviewCamera(Scene scene)
        {
            if (!scene.IsValid())
            {
                return null;
            }

            var roots = scene.GetRootGameObjects();
            for (var i = 0; i < roots.Length; i++)
            {
                if (roots[i] == null)
                {
                    continue;
                }

                var camera = roots[i].GetComponent<Camera>();
                if (camera != null)
                {
                    return camera;
                }
            }

            return null;
        }

        /// <summary>为一次会话注入加载器（测试 fake 或宿主自定义）；传 null 恢复默认 UFlow 加载器入口。仅影响之后开始的会话/克隆。</summary>
        public void SetAssetLoader(IAssetLoader loader)
        {
            _injectedLoader = loader;
        }

        // ------------------------------------------------------------------ Act / 源

        /// <summary>
        /// 切换当前 Act：先停旧会话（退订、释放运行时与加载器、销毁克隆以取干净基准）、清事件日志、时间归 0，
        /// 再按新资产校验决定可播/阻塞。传 null 清空 Act。不会修改资产。
        /// </summary>
        public void SetAsset(ActAsset asset)
        {
            if (_playDomain)
            {
                return;
            }

            if (ReferenceEquals(_asset, asset) && asset != null)
            {
                NotifyAssetEdited(asset);
                return;
            }

            StopSessionInternal(false, true);
            ClearEventLogInternal();

            if (_transientAsset && _asset != null && !EditorUtility.IsPersistent(_asset))
            {
                UnityEngine.Object.DestroyImmediate(_asset);
            }

            _asset = asset;
            _transientAsset = false;
            _lastAssetSignature = asset == null ? null : Sign(asset);
            _time = 0f;
            _needsCloneRestore = false;
            _evaluationStarted = false;
            _errorReason = null;
            _lastActionMessage = null;

            // 克隆取新的初始基准（旧会话的 Keep/Animator 等残留不进入新 Act 的基线）。
            if (_source != null && EnsurePreviewScene())
            {
                RebuildCloneInternal();
            }

            ValidateCurrent();
            _state = HasBlockingError(_problems) || _state == ActPreviewState.Error ? ActPreviewState.Error : ActPreviewState.Idle;
            _renderDirty = true;
            RaiseChanged();
        }

        /// <summary>
        /// 选择/切换预览目标（工作场景中的 GameObject 或 Prefab 资产）：先彻底停预览（停会话、清日志、时间 0），
        /// 再在隔离预览场景里从源 Instantiate 一个克隆（源对象只读）。传 null 清除目标。
        /// 返回是否成功选定合法源；失败时 <see cref="LastActionMessage"/> 给出原因。
        /// </summary>
        public bool SetSource(GameObject source)
        {
            if (_disposed || _playDomain)
            {
                return false;
            }

            if (_source != null && ReferenceEquals(_source, source) && _clone != null)
            {
                return RefreshClone();
            }

            if (source == null)
            {
                StopSessionInternal(false, true);
                ClearEventLogInternal();
                DestroyClone();
                _source = null;
                _sourceKind = ActPreviewSourceKind.None;
                _time = 0f;
                _evaluationStarted = false;
                _needsCloneRestore = false;
                _errorReason = null;
                _lastActionMessage = null;
                ValidateCurrent();
                _state = HasBlockingError(_problems) ? ActPreviewState.Error : ActPreviewState.Idle;
                FrameCamera();
                _renderDirty = true;
                RaiseChanged();
                return true;
            }

            if (!TryValidateSource(source, out var kind, out var reason))
            {
                _lastActionMessage = reason;
                return false;
            }

            if (!EnsurePreviewScene())
            {
                _lastActionMessage = "无法创建隔离的 Act 预览场景。";
                return false;
            }

            StopSessionInternal(false, true);
            ClearEventLogInternal();
            DestroyClone();
            _source = source;
            _sourceKind = kind;
            _time = 0f;
            _evaluationStarted = false;
            _needsCloneRestore = false;
            _errorReason = null;
            _lastActionMessage = null;

            var clone = CreateCloneFromSource();
            if (clone == null)
            {
                ValidateCurrent();
                _state = ActPreviewState.Error;
                _errorReason = "无法从预览源创建克隆：" + (source == null ? "(null)" : source.name);
                RaiseChanged();
                return false;
            }

            ValidateCurrent();
            _state = HasBlockingError(_problems) ? ActPreviewState.Error : ActPreviewState.Idle;
            FrameCamera();
            _renderDirty = true;
            RaiseChanged();
            return true;
        }

        /// <summary>按路径选择预览源（Prefab 资产路径或当前已加载场景对象按名字找不到时返回 false）。</summary>
        public bool SetSourceByAssetPath(string assetPath)
        {
            if (_disposed || _playDomain || string.IsNullOrEmpty(assetPath))
            {
                return false;
            }

            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            if (asset == null)
            {
                _lastActionMessage = "找不到 Prefab 资产：" + assetPath;
                return false;
            }

            return SetSource(asset);
        }

        private static bool TryValidateSource(GameObject source, out ActPreviewSourceKind kind, out string reason)
        {
            kind = ActPreviewSourceKind.None;
            reason = null;
            if (source == null)
            {
                reason = "预览目标为空。";
                return false;
            }

            if (EditorUtility.IsPersistent(source))
            {
                var path = AssetDatabase.GetAssetPath(source);
                if (string.IsNullOrEmpty(path) || !(source is GameObject))
                {
                    reason = "预览目标只能是工作场景中的 GameObject 或 Prefab 资产。";
                    return false;
                }

                var mainType = AssetDatabase.GetMainAssetTypeAtPath(path);
                if (mainType != null && mainType != typeof(GameObject))
                {
                    reason = "预览目标不是 Prefab/GameObject 资产：" + path;
                    return false;
                }

                kind = ActPreviewSourceKind.PrefabAsset;
                return true;
            }

            if (!source.scene.IsValid())
            {
                reason = "预览目标不在有效场景中。";
                return false;
            }

            if (EditorSceneManager.IsPreviewScene(source.scene))
            {
                reason = "不能选择预览场景内的对象作为预览目标；请选择工作场景中的对象或 Prefab 资产。";
                return false;
            }

            kind = ActPreviewSourceKind.SceneObject;
            return true;
        }

        /// <summary>
        /// 重新从源对象克隆（「刷新克隆」）：停会话、清日志、时间 0、销毁旧克隆并按当前源重新 Instantiate（取最新源），
        /// 再重新校验。源对象本身不被修改。
        /// </summary>
        public bool RefreshClone()
        {
            if (_disposed || _playDomain)
            {
                return false;
            }

            if (_source == null)
            {
                _lastActionMessage = "未选择预览目标，无法刷新克隆。";
                return false;
            }

            if (!EnsurePreviewScene())
            {
                _lastActionMessage = "无法创建隔离的 Act 预览场景。";
                return false;
            }

            StopSessionInternal(false, true);
            ClearEventLogInternal();
            DestroyClone();
            _time = 0f;
            _evaluationStarted = false;
            _needsCloneRestore = false;
            _errorReason = null;
            _lastActionMessage = null;

            if (CreateCloneFromSource() == null)
            {
                ValidateCurrent();
                _state = ActPreviewState.Error;
                _errorReason = "无法从预览源创建克隆。";
                RaiseChanged();
                return false;
            }

            ValidateCurrent();
            _state = HasBlockingError(_problems) ? ActPreviewState.Error : ActPreviewState.Idle;
            FrameCamera();
            _renderDirty = true;
            RaiseChanged();
            return true;
        }

        private ActRunner CreateRunnerOnClone(GameObject clone)
        {
            var runner = clone.GetComponent<ActRunner>();
            if (runner == null)
            {
                runner = clone.AddComponent<ActRunner>();
            }

            runner.AutoUpdate = false;
            runner.EditModePreviewGate = true;
            runner.IgnoreTimeScale = true;
            runner.Loop = _loop;
            runner.Speed = _speed;
            if (_injectedLoader != null)
            {
                runner.SetAssetLoader(_injectedLoader);
            }
            else
            {
                runner.SetLoaderFactory(ActPreviewRuntimeHost.SpawnDefaultLoader, ActPreviewRuntimeHost.ReleaseDefaultLoader);
            }

            return runner;
        }

        /// <summary>在预览场景里从当前源 Instantiate 一个全新克隆并挂好 Runner/加载器/渲染层；返回克隆或 null。</summary>
        private GameObject CreateCloneFromSource()
        {
            if (_source == null || !_previewScene.IsValid() || _root == null)
            {
                return null;
            }

            GameObject clone;
            try
            {
                clone = UnityEngine.Object.Instantiate(_source, _root.transform, true);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ActPreviewController] 克隆预览目标失败：" + exception.Message);
                return null;
            }

            if (clone == null)
            {
                return null;
            }

            clone.name = _source.name + ActPreviewScene.CloneSuffix;
            // 克隆子树放到专用渲染层：预览相机只渲染这一层，工作场景对象/其它场景对象不会混入预览画面，也不受其碰撞影响。
            var transforms = clone.GetComponentsInChildren<Transform>(true);
            for (var i = 0; i < transforms.Length; i++)
            {
                if (transforms[i] != null)
                {
                    transforms[i].gameObject.layer = ActPreviewScene.RenderLayer;
                }
            }

            _clone = clone;
            _runner = CreateRunnerOnClone(clone);
            SubscribeRunner(_runner);
            _liveSession = false;
            return clone;
        }

        private void DestroyClone()
        {
            UnsubscribeRunner();
            var clone = _clone;
            _clone = null;
            _runner = null;
            _liveSession = false;
            if (clone != null)
            {
                DestroyObject(clone);
            }
        }

        private static void DestroyObject(UnityEngine.Object target)
        {
            if (target == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(target);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        /// <summary>销毁旧克隆并从源重新 Instantiate（取干净初始基准），不启动会话。成功后重新应用相机取景。</summary>
        private void RebuildCloneInternal()
        {
            DestroyClone();
            var clone = CreateCloneFromSource();
            if (clone == null)
            {
                return;
            }

            FrameCamera();
            _renderDirty = true;
        }

        // ------------------------------------------------------------------ 校验 / 编辑

        private static string Sign(ActAsset asset)
        {
            try
            {
                return EditorJsonUtility.ToJson(asset);
            }
            catch (Exception)
            {
                return asset.GetInstanceID().ToString(CultureInfo.InvariantCulture);
            }
        }

        private void ValidateCurrent()
        {
            _problems.Clear();
            if (_asset == null)
            {
                return;
            }

            var target = _clone != null ? _clone : null;
            List<ActProblem> problems;
            try
            {
                problems = ActValidator.Validate(_asset, target);
            }
            catch (Exception exception)
            {
                _problems.Add(new ActProblem(ActProblemSeverity.Error, "校验异常：" + exception.Message));
                return;
            }

            for (var i = 0; i < problems.Count; i++)
            {
                _problems.Add(problems[i]);
            }
        }

        /// <summary>
        /// 窗口在每次校验/刷新时通知控制器：若 Act 数据自上次编译后发生变化，安全重建（校验 → 错误则停并阻塞；
        /// 通过则重新克隆取干净基准并在原时间静默 Seek 重建，不保留半旧规划）；若同一 Act 引用但校验状态变化则刷新门禁。
        /// </summary>
        public void NotifyAssetEdited(ActAsset asset)
        {
            if (_disposed || _playDomain)
            {
                return;
            }

            if (!ReferenceEquals(asset, _asset))
            {
                SetAsset(asset);
                return;
            }

            if (asset == null)
            {
                if (_problems.Count > 0)
                {
                    _problems.Clear();
                    RaiseChanged();
                }

                return;
            }

            var signature = Sign(asset);
            if (!string.Equals(signature, _lastAssetSignature, StringComparison.Ordinal))
            {
                HandleAssetMutated(signature);
                return;
            }

            // 数据未变：刷新校验（目标相关的校验可能变化，例如刚选目标或外部改了组件）。
            var hadErrors = HasBlockingError(_problems);
            var previousCount = _problems.Count;
            ValidateCurrent();
            var hasErrors = HasBlockingError(_problems);
            var stateWasError = _state == ActPreviewState.Error;
            if (hasErrors)
            {
                if (!stateWasError || !hadErrors)
                {
                    StopSessionInternal(true, true);
                    _errorReason = null;
                    _evaluationStarted = false;
                    _state = ActPreviewState.Error;
                    RaiseChanged();
                }
            }
            else if (stateWasError && string.IsNullOrEmpty(_errorReason))
            {
                _state = ActPreviewState.Idle;
                _needsCloneRestore = true;
                RaiseChanged();
            }
            else if (previousCount != _problems.Count)
            {
                RaiseChanged();
            }
        }

        private void HandleAssetMutated(string newSignature)
        {
            var wasPlaying = _state == ActPreviewState.Playing || _state == ActPreviewState.Preparing;
            var wasPaused = _state == ActPreviewState.Paused;
            var wasError = _state == ActPreviewState.Error;
            var hadLiveSession = _liveSession || wasPlaying || wasPaused;
            var oldTime = _time;
            _lastAssetSignature = newSignature;

            // 1) 先校验（以当前克隆为目标；随后无论是否重建都会重新校验）。
            var target = _clone != null ? _clone : null;
            _problems.Clear();
            var validation = ActValidator.Validate(_asset, target);
            for (var i = 0; i < validation.Count; i++)
            {
                _problems.Add(validation[i]);
            }

            if (HasBlockingError(_problems))
            {
                // 新数据有 Error：停止并禁止继续预览；克隆重建回初始状态（不保留旧数据的部分写入）。
                StopSessionInternal(true, true);
                ClearEventLogInternal();
                _time = 0f;
                _evaluationStarted = false;
                _needsCloneRestore = false;
                _errorReason = null;
                _state = ActPreviewState.Error;
                _renderDirty = true;
                RaiseChanged();
                return;
            }

            if (_clone == null)
            {
                _state = ActPreviewState.Idle;
                _errorReason = null;
                RaiseChanged();
                return;
            }

            if (!hadLiveSession)
            {
                // 空闲/已播完状态下的数据修改：只需重校验并准备干净基准；若之前是运行错误态，重建克隆恢复初始。
                if (wasError)
                {
                    StopSessionInternal(true, true);
                    _time = 0f;
                    _evaluationStarted = false;
                    _needsCloneRestore = false;
                }

                _errorReason = null;
                _state = ActPreviewState.Idle;
                RaiseChanged();
                return;
            }

            // 2) 正在播放/暂停/准备中：安全重建——销毁旧会话与旧克隆（避免旧数据的 Keep/Animator/基线残留），
            //    以新数据重新编译，并在原时间静默 Seek（原时间钳制到新时长）重建；播放中的继续播放，暂停中的保持暂停。
            DestroyClone();
            var clone = CreateCloneFromSource();
            ClearEventLogInternal();
            _time = 0f;
            _evaluationStarted = false;
            _needsCloneRestore = false;
            _errorReason = null;
            if (clone == null)
            {
                _state = ActPreviewState.Error;
                _errorReason = "Act 修改后重建预览克隆失败。";
                RaiseChanged();
                return;
            }

            FrameCamera();
            var clamped = Mathf.Clamp(oldTime, 0f, Mathf.Max(0f, _asset.Duration));
            _pendingApplyTime = clamped;
            _pendingResume = wasPlaying;
            StartSessionInternal();
            if (_state == ActPreviewState.Playing && (_pendingApplyTime.HasValue || _pendingScrubFrom.HasValue))
            {
                // 同步就绪：立即应用 pending（Seek + 暂停/继续）；异步准备时等 Started 回调再应用。
                ApplyPendingAfterStart();
            }

            _renderDirty = true;
            RaiseChanged();
        }

        // ------------------------------------------------------------------ 播放控制

        /// <summary>
        /// 播放/继续：空闲时从 0 开始新一轮（先清事件日志并确保克隆重置到初始状态）；暂停时从当前时间继续；
        /// 门禁不通过（未选目标/未打开 Act/有 Error/正在加载）时拒绝并写入 <see cref="LastActionMessage"/>，不抛异常。
        /// </summary>
        public bool Play()
        {
            if (_disposed)
            {
                return false;
            }

            if (_playDomain)
            {
                return PlayPlayDomain();
            }

            EnsureAssetCurrent();

            if (_state == ActPreviewState.Playing || _state == ActPreviewState.Preparing)
            {
                return true;
            }

            if (_state == ActPreviewState.Paused && _runner != null && _liveSession)
            {
                var reason = GateReason;
                if (reason != null)
                {
                    _lastActionMessage = reason;
                    return false;
                }

                _runner.Resume();
                if (_runner.State == ActRunnerState.Playing)
                {
                    _state = ActPreviewState.Playing;
                    _needsCloneRestore = false;
                    RaiseChanged();
                    return true;
                }

                _lastActionMessage = _errorReason ?? "无法继续预览。";
                return false;
            }

            var gate = GateReason;
            if (gate != null)
            {
                _lastActionMessage = gate;
                return false;
            }

            _lastActionMessage = null;
            if (_needsCloneRestore && _source != null)
            {
                RebuildCloneInternal();
            }

            _needsCloneRestore = false;
            _errorReason = null;
            _time = 0f;
            _evaluationStarted = false;
            _pendingApplyTime = null;
            ClearEventLogInternal();
            return StartSessionInternal();
        }

        /// <summary>暂停：仅 Playing 时生效（时间与自动推进停止，可在当前时间擦洗或继续）；其它状态幂等忽略。</summary>
        public void Pause()
        {
            if (_disposed)
            {
                return;
            }

            if (_playDomain)
            {
                var playRunner = _playHost == null ? null : _playHost.Runner;
                if (playRunner != null && playRunner.State == ActRunnerState.Playing)
                {
                    playRunner.Pause();
                    _state = MapRunnerState(playRunner.State);
                    RaiseChanged();
                }

                return;
            }

            if (_state != ActPreviewState.Playing || _runner == null)
            {
                return;
            }

            _runner.Pause();
            _time = _runner.CurrentTime;
            _state = _runner.State == ActRunnerState.Paused ? ActPreviewState.Paused : _state;
            RaiseChanged();
        }

        /// <summary>
        /// 停止：停会话、清日志、时间归 0，并重建克隆以恢复初始状态（Transform/数值/Animator 等全部回到初始；若校验有 Error 则仍为阻塞态）。
        /// 幂等；可在任意状态调用。
        /// </summary>
        public void Stop()
        {
            if (_disposed || _playDomain)
            {
                return;
            }

            StopSessionInternal(true, true);
            _time = 0f;
            _evaluationStarted = false;
            _needsCloneRestore = false;
            _pendingApplyTime = null;
            _errorReason = null;
            _lastActionMessage = null;
            ClearEventLogInternal();
            ValidateCurrent();
            _state = HasBlockingError(_problems) ? ActPreviewState.Error : ActPreviewState.Idle;
            _renderDirty = true;
            RaiseChanged();
        }

        /// <summary>设置循环开关；立即作用于当前会话，并在下一轮播放/重建时保持。</summary>
        public void SetLoop(bool loop)
        {
            if (_disposed)
            {
                return;
            }

            _loop = loop;
            if (_playDomain)
            {
                if (_playHost != null && _playHost.Runner != null)
                {
                    _playHost.Runner.Loop = loop;
                }

                RaiseChanged();
                return;
            }

            if (_runner != null)
            {
                _runner.Loop = loop;
            }

            RaiseChanged();
        }

        /// <summary>设置速度倍率（钳制到 [0.1, 8]；非法值回退 1）；只缩放时间步长，不改变节点区间与拉伸率。</summary>
        public void SetSpeed(float speed)
        {
            if (_disposed)
            {
                return;
            }

            if (float.IsNaN(speed) || float.IsInfinity(speed))
            {
                speed = 1f;
            }

            _speed = Mathf.Clamp(speed, MinSpeed, MaxSpeed);
            if (_playDomain)
            {
                if (_playHost != null && _playHost.Runner != null)
                {
                    _playHost.Runner.Speed = _speed;
                }

                RaiseChanged();
                return;
            }

            if (_runner != null)
            {
                _runner.Speed = _speed;
            }

            RaiseChanged();
        }

        /// <summary>
        /// 编辑器预览的 Seek/擦洗：立即把克隆求值到目标时间（钳制 0..Duration）。空闲时创建暂停会话并从 0 静默重建到目标；
        /// 播放中先暂停自动推进再 Seek（随后可按播放/继续从该时间恢复）；暂停中直接 Seek。只把本次从旧时间到新时间真正越过的
        /// 事件键边界写入日志（反向擦洗越过同样记录并标反向），不重放历史、不调用业务订阅者。
        /// </summary>
        public bool Seek(float time)
        {
            if (_disposed)
            {
                return false;
            }

            if (_playDomain)
            {
                return SeekPlayDomain(time);
            }

            EnsureAssetCurrent();
            var gate = GateReason;
            if (gate != null)
            {
                _lastActionMessage = gate;
                return false;
            }

            if (_clone == null || _asset == null)
            {
                return false;
            }

            var duration = _asset.Duration;
            if (float.IsNaN(time) || time < 0f)
            {
                time = 0f;
            }
            else if (time > duration)
            {
                time = duration;
            }

            if (duration <= 0f)
            {
                // 空 Act：没有可求值的内容，时间固定 0。
                _time = 0f;
                _state = ActPreviewState.Idle;
                _lastActionMessage = "当前 Act 时长为 0，没有可擦洗的内容。";
                RaiseChanged();
                return true;
            }

            var oldTime = _time;
            var wasEvaluated = _evaluationStarted;
            var wasPlaying = _state == ActPreviewState.Playing || _state == ActPreviewState.Preparing;

            if (_state == ActPreviewState.Playing && _runner != null)
            {
                _runner.Pause();
                _state = ActPreviewState.Paused;
            }

            if (_state == ActPreviewState.Preparing)
            {
                // 尚在异步准备：取消本次准备，改以暂停会话从目标时间重建（同步路径；若新会话仍需异步，等 Started 再应用）。
                StopRunnerSessionOnly();
                _state = ActPreviewState.Idle;
            }

            var hadLive = _liveSession && _runner != null && (_runner.State == ActRunnerState.Paused || _runner.State == ActRunnerState.Playing);
            if (!hadLive)
            {
                if (_state == ActPreviewState.Error)
                {
                    // 运行时/准备错误：先清错并重建干净克隆再试。
                    StopSessionInternal(true, false);
                }

                if (_needsCloneRestore || _clone == null)
                {
                    RebuildCloneInternal();
                    _needsCloneRestore = false;
                }

                _pendingApplyTime = time;
                _pendingResume = false;
                _pendingScrubFrom = oldTime;
                StartSessionInternal();
                if (_state == ActPreviewState.Playing)
                {
                    // 同步就绪：立即应用 pending（Seek + 暂停）。
                    ApplyPendingAfterStart();
                }

                if (_state == ActPreviewState.Error)
                {
                    _lastActionMessage = GateReason ?? _errorReason ?? "无法擦洗预览。";
                    return false;
                }

                return _state == ActPreviewState.Paused || _state == ActPreviewState.Playing || _state == ActPreviewState.Preparing;
            }

            if (_runner == null)
            {
                return false;
            }

            if (_runner.State != ActRunnerState.Paused)
            {
                if (_runner.State == ActRunnerState.Playing)
                {
                    _runner.Pause();
                }
                else
                {
                    return false;
                }
            }

            var ok = _runner.Seek(time, false);
            if (!ok)
            {
                AdoptRuntimeFailure();
                return false;
            }

            AdoptRunnerProblems();
            _time = _runner.CurrentTime;
            _evaluationStarted = true;
            LogScrubCrossings(oldTime, _time, !wasEvaluated, wasPlaying);
            _needsCloneRestore = false;
            _state = ActPreviewState.Paused;
            _renderDirty = true;
            RaiseChanged();
            return true;
        }

        /// <summary>Seek 的别名（播放头擦洗语义一致）。Alias of <see cref="Seek(float)"/> for scrubbing.</summary>
        public bool ScrubTo(float time) => Seek(time);

        /// <summary>
        /// Play 域隔离预览下的擦洗：暂停真实 Runner 并静默 Seek 到目标时间（不补发进入事件/冲量），
        /// 克隆立即求值到该时刻，随后可用 <see cref="Play"/> 从该时刻继续。
        /// </summary>
        public bool SeekPlayDomain(float time)
        {
            if (_disposed || !_playDomain)
            {
                return false;
            }

            var host = _playHost;
            var runner = host == null ? null : host.Runner;
            if (runner == null || !host.Succeeded)
            {
                _lastActionMessage = GateReason ?? "Play 模式预览尚未就绪。";
                return false;
            }

            var duration = runner.Duration;
            if (float.IsNaN(time) || time < 0f)
            {
                time = 0f;
            }
            else if (time > duration)
            {
                time = duration;
            }

            if (runner.State == ActRunnerState.Preparing)
            {
                // 资源尚在异步准备：记下目标时间，等真实 Runner 进入 Playing 后立即暂停并 Seek 到该时间。
                _pendingPlayScrub = time;
                _lastActionMessage = null;
                return true;
            }

            if (runner.State == ActRunnerState.Error)
            {
                _lastActionMessage = string.IsNullOrEmpty(runner.LastError) ? "Play 模式预览运行失败。" : runner.LastError;
                return false;
            }

            if (runner.State == ActRunnerState.Idle)
            {
                // 已播完 / 尚未开始：从头重建隔离宿主（干净克隆与干净基准）后暂停在目标时间。
                _pendingPlayScrub = null;
                if (!RestartPlayHostFromCurrent())
                {
                    return false;
                }

                runner = _playHost == null ? null : _playHost.Runner;
                if (runner == null)
                {
                    return false;
                }
            }

            if (runner.State == ActRunnerState.Playing)
            {
                runner.Pause();
            }

            if (!runner.Seek(time, false))
            {
                _lastActionMessage = string.IsNullOrEmpty(runner.LastError) ? "Play 模式预览擦洗失败。" : runner.LastError;
                return false;
            }

            _playCompleted = false;
            _playTime = runner.CurrentTime;
            _state = ActPreviewState.Paused;
            _lastActionMessage = null;
            _renderDirty = true;
            RaiseChanged();
            return true;
        }

        /// <summary>
        /// Play 域预览的播放/继续：Playing/Preparing 直接视为成功；Paused 时恢复真实 Runner；
        /// 已自然播完（Idle）时重新开始一轮（从时间 0 重建真实会话）。
        /// </summary>
        private bool PlayPlayDomain()
        {
            var host = _playHost;
            var runner = host == null ? null : host.Runner;
            if (runner == null || !host.Succeeded)
            {
                _lastActionMessage = GateReason ?? "Play 模式预览尚未就绪。";
                return false;
            }

            if (runner.State == ActRunnerState.Playing || runner.State == ActRunnerState.Preparing)
            {
                _state = MapRunnerState(runner.State);
                return true;
            }

            if (runner.State == ActRunnerState.Paused)
            {
                runner.Resume();
                if (runner.State == ActRunnerState.Playing)
                {
                    _pendingPlayScrub = null;
                    _playCompleted = false;
                    _state = ActPreviewState.Playing;
                    _lastActionMessage = null;
                    RaiseChanged();
                    return true;
                }
            }
            else if (runner.State == ActRunnerState.Idle && _asset != null)
            {
                _playCompleted = false;
                if (RestartPlayHostFromCurrent())
                {
                    _lastActionMessage = null;
                    return true;
                }
            }

            _lastActionMessage = string.IsNullOrEmpty(runner.LastError)
                ? "无法继续 Play 模式预览。"
                : runner.LastError;
            return false;
        }

        /// <summary>
        /// Play 域：销毁当前宿主并按当前源/Act 重新启动一轮隔离预览（新克隆 + 新 Runner，取干净初始基准），
        /// 用于自然播完后的重新播放与播放头擦洗重建。返回是否成功启动。
        /// </summary>
        private bool RestartPlayHostFromCurrent()
        {
            var oldHost = _playHost;
            if (oldHost != null)
            {
                var oldRunner = oldHost.Runner;
                if (oldRunner != null)
                {
                    oldRunner.StateChanged -= HandlePlayRunnerStateChanged;
                    oldRunner.EventRaised -= HandlePlayRunnerEventRaised;
                    oldRunner.Completed -= HandlePlayRunnerCompleted;
                }

                try
                {
                    oldHost.Dispose();
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception);
                }

                _playHost = null;
            }

            _playHostFailed = false;
            _playError = null;
            _playCompleted = false;
            _playTime = 0f;
            _problems.Clear();

            var source = _source;
            var asset = _asset;
            if (source == null || asset == null)
            {
                _state = ActPreviewState.Error;
                _errorReason = "找不到预览源或 Act，无法重新开始 Play 模式预览。";
                RaiseChanged();
                return false;
            }

            ActPreviewRuntimeHost host;
            try
            {
                host = ActPreviewRuntimeHost.Start(source, asset, null, null, null, null, null, _loop, _speed);
            }
            catch (Exception exception)
            {
                _state = ActPreviewState.Error;
                _playError = "重新开始 Play 模式预览失败：" + exception.Message;
                RaiseChanged();
                return false;
            }

            _playHost = host;
            var runner = host.Runner;
            if (runner != null)
            {
                runner.StateChanged += HandlePlayRunnerStateChanged;
                runner.EventRaised += HandlePlayRunnerEventRaised;
                runner.Completed += HandlePlayRunnerCompleted;
                for (var i = 0; i < runner.Problems.Count; i++)
                {
                    _problems.Add(runner.Problems[i]);
                }
            }

            host.ApplyRenderLayer(ActPreviewScene.RenderLayer);
            EnsureRenderTexture(320, 200);
            host.FrameCamera();

            if (!host.Succeeded)
            {
                _state = ActPreviewState.Error;
                _errorReason = runner != null && !string.IsNullOrEmpty(runner.LastError)
                    ? runner.LastError
                    : "Play 模式预览启动失败。";
                _renderDirty = true;
                RaiseChanged();
                return false;
            }

            _state = MapRunnerState(host.RunnerState);
            _renderDirty = true;
            RaiseChanged();
            return true;
        }

        /// <summary>
        /// 手动推进（真实时钟由窗口经 <see cref="EditorUpdate"/> 喂入；测试直接调用）：仅 Playing 时把 <paramref name="deltaTime"/> 秒
        /// 交给 Runner（Runner 再乘 Speed 并处理 Loop/自然完成）。非 Playing 忽略。
        /// </summary>
        public void Tick(float deltaTime)
        {
            if (_disposed || _playDomain || _state != ActPreviewState.Playing || _runner == null)
            {
                return;
            }

            if (float.IsNaN(deltaTime) || deltaTime < 0f)
            {
                deltaTime = 0f;
            }

            _runner.Tick(deltaTime);
            _evaluationStarted = true;
            // 运行期节点钩子异常会被内核降级为节点局部 Error（该节点被跳过，会话继续）；每帧同步问题列表，
            // 使窗口能及时把该节点标红并在校验摘要/属性面板列出。
            AdoptRunnerProblems();

            if (!ReferenceEquals(_runner, null))
            {
                if (_runner.State == ActRunnerState.Error)
                {
                    AdoptRuntimeFailure();
                    return;
                }

                _time = _runner.CurrentTime;
                if (_runner.State == ActRunnerState.Idle)
                {
                    // 自然播完（非循环）：停在末尾，克隆保留末态；下次 Play/Seek 前会重建克隆恢复初始基准。
                    _state = ActPreviewState.Idle;
                    _liveSession = false;
                    _needsCloneRestore = true;
                    _errorReason = null;
                    _renderDirty = true;
                    RaiseChanged();
                    return;
                }

                _renderDirty = true;
                RaiseChanged();
            }
        }

        /// <summary>
        /// 由窗口的真实编辑器时钟回调调用（<c>EditorApplication.update</c>）：EditMode 下把真实流逝秒数喂给 <see cref="Tick"/>；
        /// Play 域下等待 <c>Application.isPlaying</c> 后启动隔离宿主、读取真实运行时状态并按需请求退出。
        /// </summary>
        public void EditorUpdate(float realDeltaSeconds)
        {
            if (_disposed)
            {
                return;
            }

            if (_playDomain)
            {
                EditorUpdatePlayDomain(realDeltaSeconds);
                return;
            }

            if (_state == ActPreviewState.Playing)
            {
                Tick(realDeltaSeconds);
            }
        }

        private void EnsureAssetCurrent()
        {
            if (_asset == null)
            {
                return;
            }

            var signature = Sign(_asset);
            if (!string.Equals(signature, _lastAssetSignature, StringComparison.Ordinal))
            {
                HandleAssetMutated(signature);
            }
        }

        // ------------------------------------------------------------------ 会话内部

        private void SubscribeRunner(ActRunner runner)
        {
            if (runner == null)
            {
                return;
            }

            runner.Started += HandleRunnerStarted;
            runner.Completed += HandleRunnerCompleted;
            runner.StateChanged += HandleRunnerStateChanged;
            runner.Failed += HandleRunnerFailed;
            runner.EventRaised += HandleRunnerEventRaised;
        }

        private void UnsubscribeRunner()
        {
            var runner = _runner;
            if (runner == null)
            {
                return;
            }

            runner.Started -= HandleRunnerStarted;
            runner.Completed -= HandleRunnerCompleted;
            runner.StateChanged -= HandleRunnerStateChanged;
            runner.Failed -= HandleRunnerFailed;
            runner.EventRaised -= HandleRunnerEventRaised;
        }

        /// <summary>释放 Runner 会话但保留克隆/Runner 组件（供擦洗前取消 Preparing 用；之后会用同一 Runner 重新 Play）。</summary>
        private void StopRunnerSessionOnly()
        {
            var runner = _runner;
            _liveSession = false;
            _pendingApplyTime = null;
            _pendingScrubFrom = null;
            if (runner == null)
            {
                return;
            }

            if (runner.State != ActRunnerState.Idle)
            {
                runner.Stop();
            }

            _state = ActPreviewState.Idle;
        }

        private bool StartSessionInternal()
        {
            if (_asset == null || _clone == null || _runner == null)
            {
                return false;
            }

            if (HasBlockingError(_problems))
            {
                _state = ActPreviewState.Error;
                return false;
            }

            var runner = _runner;
            runner.AutoUpdate = false;
            runner.EditModePreviewGate = true;
            runner.Loop = _loop;
            runner.Speed = _speed;
            if (_injectedLoader != null)
            {
                runner.SetAssetLoader(_injectedLoader);
            }
            else
            {
                runner.SetLoaderFactory(ActPreviewRuntimeHost.SpawnDefaultLoader, ActPreviewRuntimeHost.ReleaseDefaultLoader);
            }

            _insidePlayCall = true;
            bool played;
            try
            {
                played = runner.Play(_asset);
            }
            finally
            {
                _insidePlayCall = false;
            }

            // 采纳 Runner 本次 Play 的完整问题列表：含结构校验、节点局部校验 Error（将跳过该节点）、Warning。
            AdoptRunnerProblems();
            _liveSession = runner.State == ActRunnerState.Playing || runner.State == ActRunnerState.Preparing;

            if (!played || runner.State == ActRunnerState.Error)
            {
                AdoptRunnerProblems();
                _state = ActPreviewState.Error;
                _errorReason = string.IsNullOrEmpty(runner.LastError) ? "预览编译/准备失败。" : runner.LastError;
                _liveSession = false;
                _time = 0f;
                _pendingApplyTime = null;
                _pendingScrubFrom = null;
                RaiseChanged();
                return false;
            }

            if (runner.State == ActRunnerState.Preparing)
            {
                _state = ActPreviewState.Preparing;
                _time = 0f;
                RaiseChanged();
                return true;
            }

            if (runner.State == ActRunnerState.Idle)
            {
                // 空 Act：Play 内已同步播完并回到 Idle。
                _state = ActPreviewState.Idle;
                _time = runner.CurrentTime;
                _liveSession = false;
                _needsCloneRestore = true;
                _evaluationStarted = true;
                _pendingApplyTime = null;
                _pendingScrubFrom = null;
                _pendingResume = false;
                RaiseChanged();
                return true;
            }

            // 同步就绪 → Playing（Started 回调通常已在 Play 内触发）；pending 在下方应用（Seek + 暂停/继续）。
            _state = MapRunnerState(runner.State);
            _time = runner.CurrentTime;
            if ((_pendingApplyTime.HasValue || _pendingScrubFrom.HasValue) && _state == ActPreviewState.Playing)
            {
                ApplyPendingAfterStart();
                return true;
            }

            RaiseChanged();
            return true;
        }

        private void ApplyPendingAfterStart()
        {
            var runner = _runner;
            if (runner == null || _state == ActPreviewState.Error)
            {
                _pendingApplyTime = null;
                _pendingScrubFrom = null;
                return;
            }

            var target = _pendingApplyTime;
            _pendingApplyTime = null;
            var from = _pendingScrubFrom;
            _pendingScrubFrom = null;
            var resume = _pendingResume;
            _pendingResume = false;

            if (runner.State == ActRunnerState.Error)
            {
                AdoptRuntimeFailure();
                return;
            }

            if (runner.State == ActRunnerState.Playing || runner.State == ActRunnerState.Paused)
            {
                if (target.HasValue)
                {
                    if (runner.State == ActRunnerState.Playing && (resume || target.Value > 0f || from.HasValue))
                    {
                        // 先保持播放态 Seek（Runner.Seek 允许 Playing 中静默重建并继续播放）。
                        if (!runner.Seek(target.Value, false))
                        {
                            AdoptRuntimeFailure();
                            return;
                        }

                        _time = runner.CurrentTime;
                        _evaluationStarted = true;
                    }
                    else if (target.Value > 0f || from.HasValue)
                    {
                        if (!runner.Seek(target.Value, false))
                        {
                            AdoptRuntimeFailure();
                            return;
                        }

                        _time = runner.CurrentTime;
                        _evaluationStarted = true;
                    }
                    else
                    {
                        _time = 0f;
                    }
                }

                if (!resume)
                {
                    if (runner.State == ActRunnerState.Playing)
                    {
                        runner.Pause();
                    }

                    _state = ActPreviewState.Paused;
                }
                else
                {
                    _state = runner.State == ActRunnerState.Paused ? ActPreviewState.Paused : ActPreviewState.Playing;
                    if (_state == ActPreviewState.Paused)
                    {
                        runner.Resume();
                        if (runner.State == ActRunnerState.Playing)
                        {
                            _state = ActPreviewState.Playing;
                        }
                    }
                }

                if (from.HasValue)
                {
                    LogScrubCrossings(from.Value, _time, true, false);
                }
            }
            else if (runner.State == ActRunnerState.Idle)
            {
                _state = ActPreviewState.Idle;
                _time = runner.CurrentTime;
                _liveSession = false;
                _needsCloneRestore = true;
            }

            _renderDirty = true;
            RaiseChanged();
        }

        private void StopSessionInternal(bool rebuildClone, bool clearLog)
        {
            StopRunnerSessionOnly();
            var runner = _runner;
            if (runner != null && runner.State != ActRunnerState.Idle)
            {
                runner.Stop();
            }

            _pendingResume = false;
            _needsCloneRestore = false;
            if (clearLog)
            {
                ClearEventLogInternal();
            }

            if (rebuildClone && _source != null && EnsurePreviewScene())
            {
                RebuildCloneInternal();
            }
        }

        private void HandleRunnerStarted(ActRunner runner)
        {
            if (!ReferenceEquals(runner, _runner) || _disposed)
            {
                return;
            }

            AdoptRunnerProblems();
            _liveSession = true;
            if (_state == ActPreviewState.Preparing)
            {
                _state = ActPreviewState.Playing;
            }

            if (!_insidePlayCall && (_pendingApplyTime.HasValue || _pendingScrubFrom.HasValue))
            {
                ApplyPendingAfterStart();
                return;
            }

            _time = runner.CurrentTime;
            if (!_insidePlayCall)
            {
                RaiseChanged();
            }
        }

        private void HandleRunnerCompleted(ActRunner runner)
        {
            if (!ReferenceEquals(runner, _runner) || _disposed)
            {
                return;
            }

            _time = runner.CurrentTime;
            _state = ActPreviewState.Idle;
            _liveSession = false;
            _needsCloneRestore = true;
            _errorReason = null;
            _renderDirty = true;
            RaiseChanged();
        }

        private void HandleRunnerStateChanged(ActRunner runner)
        {
            if (!ReferenceEquals(runner, _runner) || _disposed)
            {
                return;
            }

            // 只在会话仍存活时同步 Runner 问题；Idle（Stop/播完）时 Runner 会清空问题，不能覆盖掉控制器已校验出的
            // 结构错误列表（例如编辑出非法时长后 Stop → StateChanged(Idle)）。
            if (runner.State != ActRunnerState.Idle)
            {
                AdoptRunnerProblems();
            }

            switch (runner.State)
            {
                case ActRunnerState.Paused:
                    _state = ActPreviewState.Paused;
                    break;
                case ActRunnerState.Error:
                    AdoptRuntimeFailure();
                    return;
                case ActRunnerState.Playing:
                    if (_state == ActPreviewState.Paused || _state == ActPreviewState.Preparing)
                    {
                        _state = ActPreviewState.Playing;
                    }

                    break;
            }

            RaiseChanged();
        }

        private void HandleRunnerFailed(ActRunner runner)
        {
            if (!ReferenceEquals(runner, _runner) || _disposed)
            {
                return;
            }

            AdoptRuntimeFailure();
        }

        private void HandleRunnerEventRaised(ActEventContext context)
        {
            if (_disposed)
            {
                return;
            }

            if (context.Runner != null && !ReferenceEquals(context.Runner, _runner))
            {
                return;
            }

            // 轮次由内核在回绕时递增并随事件上下文给出：结束时刻的 Exit 属于上一轮，回绕后的 Enter 属于下一轮。
            // 控制层不再用“事件时间回退”或 Tick 预测来猜轮次（同一 Tick 跨越回绕时两者都会把轮次多算一轮）。
            AppendEvent(new ActPreviewEventEntry(context.Time, context.Key, context.Phase, context.NodeId, false, false, context.Round));
        }

        private void AdoptRuntimeFailure()
        {
            var runner = _runner;
            var message = runner != null && !string.IsNullOrEmpty(runner.LastError) ? runner.LastError : "预览运行失败。";
            AdoptRunnerProblems();
            _errorReason = message;
            _state = ActPreviewState.Error;
            _liveSession = false;
            _pendingApplyTime = null;
            _pendingScrubFrom = null;
            _pendingResume = false;
            _time = runner != null ? runner.CurrentTime : _time;
            _renderDirty = true;
            RaiseChanged();
        }

        private void AdoptRunnerProblems()
        {
            _problems.Clear();
            var runner = _runner;
            if (runner == null)
            {
                return;
            }

            var problems = runner.Problems;
            for (var i = 0; i < problems.Count; i++)
            {
                _problems.Add(problems[i]);
            }
        }

        // ------------------------------------------------------------------ 事件日志

        private void ClearEventLogInternal()
        {
            if (_events.Count == 0)
            {
                return;
            }

            _events.Clear();
            _logVersion++;
        }

        /// <summary>清空可见事件日志（UI「清空日志」按钮）。</summary>
        public void ClearEventLog()
        {
            if (_disposed)
            {
                return;
            }

            ClearEventLogInternal();
            RaiseChanged();
        }

        private void AppendEvent(ActPreviewEventEntry entry)
        {
            if (_events.Count >= MaxEventLogEntries)
            {
                _events.RemoveAt(0);
            }

            _events.Add(entry);
            _logVersion++;
            RaiseChanged();
        }

        private static readonly List<EventBoundary> BoundaryBuffer = new List<EventBoundary>();

        private struct EventBoundary
        {
            public float Time;
            public string Key;
            public ActEventPhase Phase;
            public string NodeId;
            public int TrackIndex;
            public int NodeIndex;
            public int Order;
        }

        private static void CollectEventBoundaries(ActAsset asset, List<EventBoundary> into)
        {
            into.Clear();
            if (asset == null || asset.tracks == null)
            {
                return;
            }

            var order = 0;
            for (var t = 0; t < asset.tracks.Count; t++)
            {
                var track = asset.tracks[t];
                if (track == null || track.nodes == null)
                {
                    continue;
                }

                for (var n = 0; n < track.nodes.Count; n++)
                {
                    if (!(track.nodes[n] is ActEventKeyNode node) || node == null)
                    {
                        continue;
                    }

                    var trigger = node.trigger;
                    var hasEnter = trigger == ActEventTrigger.Enter || trigger == ActEventTrigger.Both;
                    var hasExit = trigger == ActEventTrigger.Exit || trigger == ActEventTrigger.Both;
                    if (!hasEnter && !hasExit)
                    {
                        continue;
                    }

                    if (hasEnter)
                    {
                        into.Add(new EventBoundary
                        {
                            Time = node.start,
                            Key = node.key,
                            Phase = ActEventPhase.Enter,
                            NodeId = node.id,
                            TrackIndex = t,
                            NodeIndex = n,
                            Order = order++
                        });
                    }

                    if (hasExit)
                    {
                        into.Add(new EventBoundary
                        {
                            Time = node.start + node.length,
                            Key = node.key,
                            Phase = ActEventPhase.Exit,
                            NodeId = node.id,
                            TrackIndex = t,
                            NodeIndex = n,
                            Order = order++
                        });
                    }
                }
            }

            if (into.Count > 1)
            {
                into.Sort(CompareBoundaries);
            }
        }

        private static int CompareBoundaries(EventBoundary left, EventBoundary right)
        {
            var byTime = left.Time.CompareTo(right.Time);
            if (byTime != 0)
            {
                return byTime;
            }

            // 同刻：Exit 先于 Enter（与内核边界顺序一致），再按轨道/节点/顺序。
            var byKind = (left.Phase == ActEventPhase.Exit ? 0 : 1).CompareTo(right.Phase == ActEventPhase.Exit ? 0 : 1);
            if (byKind != 0)
            {
                return byKind;
            }

            var byTrack = left.TrackIndex.CompareTo(right.TrackIndex);
            if (byTrack != 0)
            {
                return byTrack;
            }

            var byNode = left.NodeIndex.CompareTo(right.NodeIndex);
            return byNode != 0 ? byNode : left.Order.CompareTo(right.Order);
        }

        /// <summary>
        /// 擦洗穿越日志：只记录从 <paramref name="from"/> 到 <paramref name="to"/> 真正越过的边界（正向 (from,to]；反向 (to,from]）。
        /// <paramref name="includeAtFrom"/> 用于从「尚未求值」的 0 时刻开始首次擦洗时把 0 时刻的进入边界计入；
        /// <paramref name="wasPlaying"/> 仅用于语义文档（播放中擦洗会先暂停再 Seek）。
        /// </summary>
        private void LogScrubCrossings(float from, float to, bool includeAtFrom, bool wasPlaying)
        {
            if (Mathf.Abs(to - from) <= 1e-5f)
            {
                return;
            }

            var asset = _asset;
            if (asset == null)
            {
                return;
            }

            CollectEventBoundaries(asset, BoundaryBuffer);
            if (BoundaryBuffer.Count == 0)
            {
                return;
            }

            if (to > from)
            {
                var lower = includeAtFrom ? from - Epsilon : from + Epsilon;
                for (var i = 0; i < BoundaryBuffer.Count; i++)
                {
                    var boundary = BoundaryBuffer[i];
                    if (IsNodeSkipped(boundary.TrackIndex, boundary.NodeIndex, boundary.NodeId))
                    {
                        continue;
                    }

                    if (boundary.Time > lower && boundary.Time <= to + Epsilon)
                    {
                        AppendEvent(new ActPreviewEventEntry(boundary.Time, boundary.Key, boundary.Phase, boundary.NodeId, true, false, 0));
                    }
                }
            }
            else
            {
                for (var i = BoundaryBuffer.Count - 1; i >= 0; i--)
                {
                    var boundary = BoundaryBuffer[i];
                    if (IsNodeSkipped(boundary.TrackIndex, boundary.NodeIndex, boundary.NodeId))
                    {
                        continue;
                    }

                    if (boundary.Time > to - Epsilon && boundary.Time <= from + Epsilon)
                    {
                        AppendEvent(new ActPreviewEventEntry(boundary.Time, boundary.Key, boundary.Phase, boundary.NodeId, true, true, 0));
                    }
                }
            }
        }

        /// <summary>
        /// 该节点是否已被内核禁用并跳过（节点局部 Error）：擦洗日志的边界模拟只对真实执行的节点记录事件，
        /// 被跳过的坏节点即使时间上被「越过」也不应出现在事件日志里。
        /// </summary>
        private bool IsNodeSkipped(int trackIndex, int nodeIndex, string nodeId)
        {
            var problems = _problems;
            for (var i = 0; i < problems.Count; i++)
            {
                var problem = problems[i];
                if (problem.IsError && !problem.BlocksPlayback &&
                    ((problem.TrackIndex == trackIndex && problem.NodeIndex == nodeIndex) ||
                     (!string.IsNullOrEmpty(nodeId) && string.Equals(problem.NodeId, nodeId, StringComparison.Ordinal))))
                {
                    return true;
                }
            }

            return false;
        }

        // ------------------------------------------------------------------ 渲染

        /// <summary>创建/调整预览渲染纹理尺寸（由预览视图的 GeometryChanged 调用）；返回当前纹理。</summary>
        public RenderTexture EnsureRenderTexture(int width, int height)
        {
            if (_disposed)
            {
                return null;
            }

            var texture = ActPreviewScene.EnsureRenderTexture(_renderTexture, width, height, ref _rtWidth, ref _rtHeight);
            if (!ReferenceEquals(texture, _renderTexture))
            {
                _renderTexture = texture;
                _renderDirty = true;
                TextureChanged?.Invoke();
            }

            return _renderTexture;
        }

        /// <summary>按需把预览相机渲染进 <see cref="Texture"/>：脏（克隆/定位/状态变化）或播放中时渲染；返回是否渲染。</summary>
        public bool RenderIfNeeded()
        {
            if (_disposed || _renderTexture == null)
            {
                return false;
            }

            var playing = _playDomain
                ? _playHost != null && _playHost.RunnerState == ActRunnerState.Playing
                : _state == ActPreviewState.Playing;
            if (!_renderDirty && !playing)
            {
                return false;
            }

            Camera camera = null;
            if (_playDomain)
            {
                if (_playHost != null)
                {
                    camera = _playHost.RenderCamera;
                    if (camera != null)
                    {
                        camera.cullingMask = 1 << ActPreviewScene.RenderLayer;
                    }
                }
            }
            else
            {
                camera = _camera;
            }

            if (camera == null)
            {
                return false;
            }

            // 画面跟随克隆：Transform/动画节点会让克隆移动，若相机只在建立/刷新克隆时框一次，播放到后段克隆会离开视野。
            // 每次真正渲染前按克隆当前包围盒重新取景（相机只属于预览场景/临时运行时场景，不写任何持久设置）。
            try
            {
                if (_playDomain)
                {
                    if (_playHost != null)
                    {
                        _playHost.FrameCamera();
                        camera = _playHost.RenderCamera;
                    }
                }
                else if (_previewScene.IsValid())
                {
                    FrameCamera();
                    camera = _camera;
                }
            }
            catch (Exception)
            {
                // 取景失败不应阻断渲染：沿用上一次取景。
            }

            if (camera == null)
            {
                return false;
            }

            var rendered = ActPreviewScene.RenderCamera(camera, _renderTexture);
            if (rendered)
            {
                _renderDirty = false;
            }

            return rendered;
        }

        private void FrameCamera()
        {
            if (_camera == null)
            {
                _camera = FindPreviewCamera(_previewScene);
            }

            if (_camera != null && _previewScene.IsValid())
            {
                ActPreviewScene.ConfigureCamera(_camera, _previewScene, ActPreviewScene.RenderLayer);
                ActPreviewScene.FrameClone(_camera, _clone, Vector3.zero);
            }

            _renderDirty = true;
        }

        /// <summary>把当前克隆放到预览渲染层（克隆子树全部同层，避免混入工作场景对象）。</summary>
        public static int PreviewRenderLayer => ActPreviewScene.RenderLayer;

        // ------------------------------------------------------------------ Play 模式预览：交接 / Play 域

        /// <summary>
        /// 是否可以进入「Play 模式预览」：需已打开 Act、已选目标且无 Error；正在编译/已处于 Play/切换中时拒绝并给出原因。
        /// </summary>
        public bool CanEnterPlayModePreview(out string reason)
        {
            if (_disposed)
            {
                reason = "预览已关闭。";
                return false;
            }

            if (EditorApplication.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                reason = "已处于 Play 模式。";
                return false;
            }

            EnsureAssetCurrent();
            var gate = GateReason;
            if (gate != null)
            {
                reason = gate;
                return false;
            }

            if (_clone == null || _asset == null || _source == null)
            {
                reason = "请先打开 Act 并选择预览目标。";
                return false;
            }

            if (EditorApplication.isCompiling)
            {
                reason = "正在编译脚本，请稍候再进入 Play 模式预览。";
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>捕获 Play 模式交接（只读快照）并写入 SessionState 供 Play 域恢复；不进入 Play。</summary>
        public ActPreviewHandoff CapturePlayModeHandoff(int ownerId = 0, bool playRequested = true)
        {
            var handoff = ActPreviewHandoff.Capture(_asset, _source, _sourceKind, _loop, _speed);
            handoff.SaveAsPending(ownerId, playRequested);
            return handoff;
        }

        /// <summary>
        /// 进入 Play 模式前的 EditMode 挂起（在 ExitingEditMode 的 OnDisable 调用）：若无主动 Play 预览请求则捕获当前状态作为交接，
        /// 停会话、销毁克隆、关闭预览场景与 RT（保留 <see cref="Asset"/>/<see cref="Source"/> 引用供恢复兜底），供退出 Play 后重建。
        /// </summary>
        public void SuspendForPlay(int ownerId = 0)
        {
            if (_disposed || _playDomain)
            {
                return;
            }

            if (!ActPreviewHandoff.HasPending(ownerId))
            {
                var handoff = ActPreviewHandoff.Capture(_asset, _source, _sourceKind, _loop, _speed);
                handoff.SaveAsPending(ownerId, false);
            }

            StopSessionInternal(false, false);
            DestroyClone();
            _pendingApplyTime = null;
            _pendingScrubFrom = null;
            _pendingResume = false;
            _evaluationStarted = false;
            _needsCloneRestore = false;
            ClosePreviewSceneInternal();
            DestroyRenderTextureInternal();
            _suspendedForPlay = true;
            _renderDirty = true;
        }

        /// <summary>Play 域控制器初始化（窗口在 Play 域 OnEnable 调用）：等待 Application.isPlaying 后启动隔离宿主。</summary>
        public void BeginPlayDomain()
        {
            _playDomain = true;
            _disposed = false;
            _suspendedForPlay = false;
            _playPreviewRequested = ActPreviewHandoff.WasPlayRequested(_playOwnerId);
            _playHost = null;
            _playHostFailed = false;
            _playError = null;
            _playCompleted = false;
            _playExitRequested = false;
            _pendingPlayScrub = null;
            _state = ActPreviewState.Idle;
            _problems.Clear();
            _events.Clear();
            _logVersion++;
        }

        /// <summary>
        /// Play 域：在 Application.isPlaying 后从交接快照解析源/Act，在临时运行时场景启动隔离克隆与真实 ActRunner（<see cref="ActPreviewRuntimeHost"/>），
        /// 并接入窗口的预览渲染。失败时记录 <see cref="PlayError"/>（不抛异常）。
        /// </summary>
        public bool StartPlayHostFromHandoff(int ownerId = 0)
        {
            if (_disposed || !_playDomain || _playHost != null)
            {
                return false;
            }

            var handoff = ActPreviewHandoff.Load(ownerId);
            if (handoff == null)
            {
                _playHostFailed = true;
                _playError = "没有待恢复的 Play 模式预览交接数据。";
                RaiseChanged();
                return false;
            }

            var asset = handoff.ResolveAsset(out var transient);
            if (asset == null)
            {
                _playHostFailed = true;
                _playError = "无法恢复 Act 快照。";
                RaiseChanged();
                return false;
            }

            var source = handoff.ResolveSource();
            if (source == null)
            {
                _playHostFailed = true;
                _playError = "找不到预览源（原工作场景对象或 Prefab 资产）。";
                RaiseChanged();
                return false;
            }

            ActPreviewRuntimeHost host;
            try
            {
                host = ActPreviewRuntimeHost.Start(source, asset, null, null, null, null, null, handoff.Loop, handoff.Speed);
            }
            catch (Exception exception)
            {
                if (transient)
                {
                    UnityEngine.Object.DestroyImmediate(asset);
                }

                _playHostFailed = true;
                _playError = "启动隔离 Play 预览失败：" + exception.Message;
                RaiseChanged();
                return false;
            }

            _playHost = host;
            _playTransientAsset = transient ? asset : null;
            _asset = asset;
            _source = source;
            _sourceKind = handoff.SourceKind;
            _loop = handoff.Loop;
            _speed = handoff.Speed;
            _playCompleted = false;
            _playExitRequested = false;
            _problems.Clear();
            _pendingPlayScrub = null;

            var runner = host.Runner;
            if (runner != null)
            {
                runner.StateChanged += HandlePlayRunnerStateChanged;
                runner.EventRaised += HandlePlayRunnerEventRaised;
                runner.Completed += HandlePlayRunnerCompleted;
                for (var i = 0; i < runner.Problems.Count; i++)
                {
                    _problems.Add(runner.Problems[i]);
                }
            }

            host.ApplyRenderLayer(ActPreviewScene.RenderLayer);
            EnsureRenderTexture(320, 200);
            host.FrameCamera();
            ActPreviewHandoff.MarkLaunched(ownerId, true);

            if (!host.Succeeded)
            {
                _state = ActPreviewState.Error;
                _errorReason = runner != null && !string.IsNullOrEmpty(runner.LastError) ? runner.LastError : "Play 模式预览启动失败。";
                _playHostFailed = false; // 宿主已建立并显示失败态；仍可退出 Play。
            }
            else
            {
                _state = MapRunnerState(host.RunnerState);
            }

            _renderDirty = true;
            RaiseChanged();
            return host.Succeeded;
        }

        private static ActPreviewState MapRunnerState(ActRunnerState state)
        {
            switch (state)
            {
                case ActRunnerState.Preparing:
                    return ActPreviewState.Preparing;
                case ActRunnerState.Playing:
                    return ActPreviewState.Playing;
                case ActRunnerState.Paused:
                    return ActPreviewState.Paused;
                case ActRunnerState.Error:
                    return ActPreviewState.Error;
                default:
                    return ActPreviewState.Idle;
            }
        }

        private void HandlePlayRunnerStateChanged(ActRunner runner)
        {
            if (_disposed || _playHost == null || !ReferenceEquals(runner, _playHost.Runner))
            {
                return;
            }

            switch (runner.State)
            {
                case ActRunnerState.Playing:
                    _state = ActPreviewState.Playing;
                    if (_pendingPlayScrub.HasValue)
                    {
                        // 准备期间拖动播放头：真实 Runner 刚进入 Playing，立刻暂停并静默 Seek 到目标时间。
                        var target = _pendingPlayScrub.Value;
                        _pendingPlayScrub = null;
                        runner.Pause();
                        if (runner.State == ActRunnerState.Paused && runner.Seek(target, false))
                        {
                            _playTime = runner.CurrentTime;
                            _state = ActPreviewState.Paused;
                            _lastActionMessage = null;
                            _renderDirty = true;
                        }
                    }

                    break;
                case ActRunnerState.Paused:
                    _state = ActPreviewState.Paused;
                    break;
                case ActRunnerState.Preparing:
                    _state = ActPreviewState.Preparing;
                    break;
                case ActRunnerState.Error:
                    _state = ActPreviewState.Error;
                    _errorReason = string.IsNullOrEmpty(runner.LastError) ? "Play 模式预览运行失败。" : runner.LastError;
                    _problems.Clear();
                    for (var i = 0; i < runner.Problems.Count; i++)
                    {
                        _problems.Add(runner.Problems[i]);
                    }

                    break;
                case ActRunnerState.Idle:
                    if (_state != ActPreviewState.Playing)
                    {
                        _state = ActPreviewState.Idle;
                    }

                    break;
            }

            RaiseChanged();
        }

        private void HandlePlayRunnerEventRaised(ActEventContext context)
        {
            if (_disposed || _playHost == null || !ReferenceEquals(context.Runner, _playHost.Runner))
            {
                return;
            }

            AppendEvent(new ActPreviewEventEntry(context.Time, context.Key, context.Phase, context.NodeId, false, false, context.Round));
        }

        private void HandlePlayRunnerCompleted(ActRunner runner)
        {
            if (_disposed || _playHost == null || !ReferenceEquals(runner, _playHost.Runner))
            {
                return;
            }

            _playCompleted = true;
            _state = ActPreviewState.Idle;
            RaiseChanged();
        }

        private void EditorUpdatePlayDomain(float realDeltaSeconds)
        {
            if (_playHost == null && !_playHostFailed)
            {
                // 只有由「Play 模式预览」按钮主动发起的进入才启动隔离宿主；普通 Unity Play 只挂起预览，退出后恢复。
                if (_playPreviewRequested && Application.isPlaying && !EditorApplication.isCompiling)
                {
                    StartPlayHostFromHandoff(_playOwnerId);
                }

                return;
            }

            if (_playHost == null)
            {
                return;
            }

            var runner = _playHost.Runner;
            var time = _playHost.CurrentTime;
            var changed = Mathf.Abs(time - _playTime) > 1e-5f;
            _playTime = time;
            if (runner != null)
            {
                if (runner.Problems.Count != _problems.Count)
                {
                    _problems.Clear();
                    for (var i = 0; i < runner.Problems.Count; i++)
                    {
                        _problems.Add(runner.Problems[i]);
                    }

                    changed = true;
                }

                var mapped = MapRunnerState(runner.State);
                if (runner.State == ActRunnerState.Idle && _playCompleted)
                {
                    mapped = ActPreviewState.Idle;
                }

                if (mapped != _state)
                {
                    _state = mapped;
                    changed = true;
                }
            }

            _renderDirty = true;
            if (changed)
            {
                RaiseChanged();
            }

            if (_playAutoExit && _playCompleted && !_playExitRequested)
            {
                _playExitRequested = true;
                ExitPlayMode();
            }
        }

        private float _playTime;
        private int _playOwnerId;
        private float? _pendingPlayScrub;

        /// <summary>Play 域启动时使用的窗口归属 id（必须在 <see cref="StartPlayHostFromHandoff"/> 前由窗口设置）。</summary>
        public int PlayOwnerId
        {
            get => _playOwnerId;
            set => _playOwnerId = value;
        }

        /// <summary>请求退出 Play 模式（Play 模式预览的「退出」/自动结束）。</summary>
        public void ExitPlayMode()
        {
            if (_disposed)
            {
                return;
            }

            if (Application.isPlaying)
            {
                EditorApplication.isPlaying = false;
            }
        }

        /// <summary>Play 域挂起时（ExitingPlayMode 回调）先停止宿主 Runner 与事件订阅；对象销毁/场景卸载由 Unity 退出 Play 完成。</summary>
        public void StopPlayHostForExit()
        {
            if (_playHost == null)
            {
                return;
            }

            var runner = _playHost.Runner;
            if (runner != null)
            {
                runner.StateChanged -= HandlePlayRunnerStateChanged;
                runner.EventRaised -= HandlePlayRunnerEventRaised;
                runner.Completed -= HandlePlayRunnerCompleted;
            }

            try
            {
                _playHost.Dispose();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }

            _playHost = null;
            _state = ActPreviewState.Idle;
            _pendingPlayScrub = null;
            DestroyRenderTextureInternal();
        }

        /// <summary>
        /// 退出 Play 回到 EditMode 后由窗口调用（在恢复的 EditMode 域里）：重建隔离预览场景、按交接（或保留的 EditMode 引用）恢复源/Act、
        /// 重置循环/速度并回到时间 0 的干净初始态。销毁 Play 域留下的同名 RT。
        /// </summary>
        public void RestoreAfterPlay(int ownerId = 0)
        {
            _disposed = false;
            _playDomain = false;
            _suspendedForPlay = false;
            _playPreviewRequested = false;
            _playHost = null;
            _playHostFailed = false;
            _playError = null;
            _playCompleted = false;
            _playExitRequested = false;
            _playTransientAsset = null;
            _pendingPlayScrub = null;

            ActPreviewScene.DestroyStrayRenderTextures(null);
            _renderTexture = null;
            _rtWidth = 0;
            _rtHeight = 0;
            _renderDirty = true;

            var handoff = ActPreviewHandoff.Load(ownerId);
            if (handoff != null)
            {
                // 优先沿用恢复域中已有的 Act / 源引用（它们就是进入 Play 前的 EditMode 对象，含未保存编辑）；
                // 仅在引用缺失/失效时用交接快照解析（路径加载或 JSON 内存副本）。
                if (_asset == null)
                {
                    var resolved = handoff.ResolveAsset(out var transient);
                    if (resolved != null)
                    {
                        _asset = resolved;
                        _transientAsset = transient;
                    }
                }

                if (_source == null)
                {
                    _source = handoff.ResolveSource();
                    _sourceKind = handoff.SourceKind;
                }
                else if (_sourceKind == ActPreviewSourceKind.None)
                {
                    _sourceKind = handoff.SourceKind;
                }

                _loop = handoff.Loop;
                _speed = Mathf.Clamp(handoff.Speed <= 0f ? 1f : handoff.Speed, MinSpeed, MaxSpeed);
            }

            DestroyClone();
            _time = 0f;
            _evaluationStarted = false;
            _needsCloneRestore = false;
            _pendingApplyTime = null;
            _pendingScrubFrom = null;
            _pendingResume = false;
            _errorReason = null;
            _lastActionMessage = null;
            _liveSession = false;
            ClearEventLogInternal();

            if (EnsurePreviewScene())
            {
                if (_source != null)
                {
                    // 校验仍有效时才克隆；即使无效也清空引用后由引导提示。
                    if (!TryValidateSource(_source, out var kind, out _))
                    {
                        _source = null;
                        _sourceKind = ActPreviewSourceKind.None;
                    }
                    else
                    {
                        _sourceKind = kind;
                        CreateCloneFromSource();
                    }
                }

                FrameCamera();
            }

            EnsureRenderTexture(320, 200);
            _lastAssetSignature = _asset == null ? null : Sign(_asset);
            ValidateCurrent();
            _state = HasBlockingError(_problems) ? ActPreviewState.Error : ActPreviewState.Idle;
            ActPreviewHandoff.ClearAll(ownerId);
            _renderDirty = true;
            RaiseChanged();
        }

        /// <summary>Play 域窗口关闭时的清理：释放宿主、RT、临时 Act，并清除本窗口交接标志。</summary>
        private void DisposePlayDomain(int ownerId)
        {
            StopPlayHostForExit();
            if (_playTransientAsset != null)
            {
                UnityEngine.Object.DestroyImmediate(_playTransientAsset);
                _playTransientAsset = null;
            }

            DestroyRenderTextureInternal();
            // 注意：不在这里清除交接快照。退出 Play 触发的域重载会先销毁 Play 域窗口（OnDisable/Dispose），而 EditMode 恢复
            // 依赖该快照重建预览；由窗口在真正关闭（Play 中关窗）或恢复完成后显式清交接。
            _disposed = true;
            _playHostFailed = false;
        }

        /// <summary>窗口退出 Play 回到 EditMode 后，提醒未启动的 Play 域（其他窗口）清理自己的交接标志。</summary>
        public void ClearPendingHandoff(int ownerId)
        {
            ActPreviewHandoff.ClearAll(ownerId);
        }

        // ------------------------------------------------------------------ 清理

        private void ClosePreviewSceneInternal()
        {
            var scene = _previewScene;
            CancelPendingHandles();
            _previewScene = default(Scene);
            _previewSceneHandle = 0;
            _root = null;
            _camera = null;
            _light = null;
            if (scene.IsValid() && EditorSceneManager.IsPreviewScene(scene))
            {
                try
                {
                    EditorSceneManager.ClosePreviewScene(scene);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[ActPreviewController] 关闭 Act 预览场景失败：" + exception.Message);
                }
            }
        }

        private void CancelPendingHandles()
        {
            // 句柄注销在 ClosePreviewSceneInternal 中通过 _previewSceneHandle 完成；这里不提前清零。
            if (_previewSceneHandle != 0)
            {
                ActPreviewScene.UnregisterHandle(_previewSceneHandle);
                _previewSceneHandle = 0;
            }
        }

        private void DestroyRenderTextureInternal()
        {
            var texture = _renderTexture;
            _renderTexture = null;
            _rtWidth = 0;
            _rtHeight = 0;
            if (texture != null)
            {
                ActPreviewScene.DestroyRenderTexture(texture);
            }
        }

        /// <summary>
        /// 彻底释放：停会话/退订、销毁克隆、关闭预览场景、释放 RT 与临时资产；幂等。窗口关闭、编译重载、异常路径调用。
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            if (_playDomain)
            {
                DisposePlayDomain(_playOwnerId);
                return;
            }

            StopSessionInternal(false, false);
            DestroyClone();
            ClosePreviewSceneInternal();
            DestroyRenderTextureInternal();
            if (_transientAsset && _asset != null && !EditorUtility.IsPersistent(_asset))
            {
                UnityEngine.Object.DestroyImmediate(_asset);
            }

            _transientAsset = false;
            _asset = null;
            _source = null;
            _sourceKind = ActPreviewSourceKind.None;
            _problems.Clear();
            _events.Clear();
            _logVersion++;
            _disposed = true;
            _state = ActPreviewState.Idle;
            _time = 0f;
            _suspendedForPlay = false;
            _pendingApplyTime = null;
            _pendingScrubFrom = null;
            _pendingResume = false;
        }

        private void RaiseChanged()
        {
            var handler = Changed;
            if (handler != null)
            {
                handler();
            }
        }
    }

    /// <summary>
    /// 编辑器域加载后的清理钩子：核对并关闭上一个域遗留的无主「Act Preview」预览场景（域重载/异常中断留下的孤儿），
    /// 不碰其它工具/SceneView 的预览场景，也不碰当前域窗口认领的预览场景。
    /// </summary>
    [InitializeOnLoad]
    internal static class ActPreviewBootstrap
    {
        static ActPreviewBootstrap()
        {
            EditorApplication.delayCall += Reconcile;
        }

        private static void Reconcile()
        {
            if (Application.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
            {
                return;
            }

            try
            {
                ActPreviewScene.ReconcileStaleHandles();
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ActPreviewBootstrap] 清理遗留预览场景失败：" + exception.Message);
            }
        }
    }
}
