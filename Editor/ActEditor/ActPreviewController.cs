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
    /// <summary>Act 编辑器预览控制器的公开状态（由轮次模型 + Runner 状态派生，不是第二状态源）。State of the Act preview controller.</summary>
    public enum ActPreviewState
    {
        /// <summary>空闲（未开始、已停止或已自然播完）。Idle / stopped / naturally completed.</summary>
        Idle = 0,

        /// <summary>正在等待节点异步资源准备（加载中）。Waiting for async resource preparation.</summary>
        Preparing = 1,

        /// <summary>正在按真实编辑器时钟播放（EditMode 直接预览）。Playing.</summary>
        Playing = 2,

        /// <summary>已暂停（时间不推进，可 Seek/恢复）。Paused.</summary>
        Paused = 3,

        /// <summary>求值/准备失败；本轮仍开放、原基线保留，可停止还原。Blocked by runtime error.</summary>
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
    /// Act 编辑器的 EditMode 直接预览控制器（不依赖 VisualElement，可在 EditMode 测试直接驱动）。它负责：
    /// 只对「当前活动专用 ACT 场景」里的真实 GameObject 目标（不克隆、不代理、不隐藏、不建工具相机/RT/自动取景）做
    /// 预览轮次调度——轮次/基线生命周期由纯状态模型 <see cref="ActPreviewRoundModel"/> 决定，所有副作用经单一
    /// <c>Execute(decision)</c> 命令执行器按序落地；首次可写动作前用 <see cref="ActPreviewRootSnapshot"/> 取目标根完整可序列化
    /// 状态作为本轮基线；停止/换目标/清目标/切 Act/离开场景/关窗按模型命令结束并还原；目标原本无 <see cref="ActRunner"/> 时
    /// 首次有效动作前临时挂载（不持久化、不进 Undo）并在清理时移除，已有 Runner 则复用并做最小接管/恢复。
    /// </summary>
    /// <remarks>
    /// <para><b>求值：</b>直接驱动目标对象上的 <see cref="ActRunner"/>（AutoUpdate=false，手动 Tick，EditModePreviewGate=true）：
    /// EditMode 可执行节点真实求值，PlayModeOnly 节点只校验/标记不执行；事件键通过 Runner 的 <c>EventRaised</c> 观察钩子写入日志。</para>
    /// <para><b>事件日志：</b>播放推进跨越边界时由内核派发一次，记录一次；擦洗只对本次擦洗真正越过的边界记录（不重放 0..t 的全部历史）；
    /// 同一时刻反复 Tick/停留不重复记录；开始新一轮/完成态重播、停止、切换 Act/目标、同 Act 编辑重建时清空日志。</para>
    /// <para><b>轮次：</b>自然播完/求值失败仍是同一未结束轮，原基线保留；只有 Stop 或换目标/清目标/切 Act/切走场景/关窗等明确动作
    /// 才结束并还原本轮。暂停、继续、调速、切循环、中途擦洗/回绕、自然播完、完成后再次播放都不重取基线。</para>
    /// </remarks>
    public sealed class ActPreviewController : IDisposable
    {
        /// <summary>日志最多保留条数（超出丢弃最旧）。Maximum event-log entries kept.</summary>
        public const int MaxEventLogEntries = 200;

        /// <summary>速度允许范围（秒/秒）。Allowed speed range.</summary>
        public const float MinSpeed = 0.1f;
        public const float MaxSpeed = 8f;

        private const float Epsilon = 1e-4f;

        private readonly ActPreviewRoundModel _rounds;
        private readonly List<ActProblem> _problems = new List<ActProblem>();
        private readonly List<ActPreviewEventEntry> _events = new List<ActPreviewEventEntry>();

        // ---- 配置 / 目标 / 运行时 ----
        private ActAsset _asset;
        private GameObject _target;
        private ActRunner _runner;
        private bool _runnerIsTemporary;
        private RunnerTakeover _runnerTakeover;
        private bool _runnerTakenOver;
        private IAssetLoader _injectedLoader;
        private string _lastAssetSignature;
        private bool _loop;
        private float _speed = 1f;

        // ---- 轮次 / 基线 / 时间 ----
        private ActPreviewRootSnapshot _baseline;
        private int _roundSerialAtStart;
        private float _time;
        private bool _evaluationStarted;
        private bool _disposed;
        private bool _ignoreRunnerCallbacks;
        private string _errorReason;
        private string _lastActionMessage;
        private string _dedicatedScenePath;

        // ---- 异步准备（Preparing）完成后的待应用 Seek/暂停/继续 ----
        private bool _hasPendingApply;
        private float _pendingApplyTime;
        private float _pendingApplyFrom;
        private bool _pendingApplyIncludeAtFrom;
        private bool _pendingApplyLogCrossings;
        private bool _pendingApplyResume;

        // ---- 事件日志 ----
        private int _logVersion;

        private struct RunnerTakeover
        {
            public bool Loop;
            public float Speed;
            public bool Enabled;
            public bool AutoUpdate;
            public bool IgnoreTimeScale;
            public bool EditModePreviewGate;
        }

        /// <summary>状态/时间/日志/校验变化时触发（播放时每个推进的时间步都会触发）。Raised when state/time/log/problems change.</summary>
        public event Action Changed;

        // ------------------------------------------------------------------ 构造

        /// <summary>创建 EditMode 直接预览控制器。初始专用场景活动状态按当前活动场景只读判定。</summary>
        public ActPreviewController()
        {
            _rounds = new ActPreviewRoundModel(null, ActPreviewSceneService.IsDedicatedSceneActive);
            _dedicatedScenePath = ActPreviewSceneService.GetDedicatedScenePath();
        }

        // ------------------------------------------------------------------ 只读状态

        /// <summary>当前预览状态（由轮次阶段与 Runner 瞬时状态派生；自然播完显示 Idle 但 <see cref="IsRoundOpen"/> 仍为 true）。</summary>
        public ActPreviewState State
        {
            get
            {
                if (_disposed)
                {
                    return ActPreviewState.Idle;
                }

                switch (_rounds.PlaybackPhase)
                {
                    case ActPreviewPlaybackPhase.Playing:
                        if (_runner != null && _runner.State == ActRunnerState.Preparing)
                        {
                            return ActPreviewState.Preparing;
                        }

                        return ActPreviewState.Playing;
                    case ActPreviewPlaybackPhase.Paused:
                        return ActPreviewState.Paused;
                    case ActPreviewPlaybackPhase.Completed:
                        return ActPreviewState.Idle;
                    case ActPreviewPlaybackPhase.Failed:
                        return ActPreviewState.Error;
                    default:
                        return ActPreviewState.Idle;
                }
            }
        }

        /// <summary>当前时间（秒，0..Duration）。Current preview time in seconds.</summary>
        public float Time => _time;

        /// <summary>总时长（秒）：当前 Act 的 Duration；无 Act 为 0。Total duration in seconds.</summary>
        public float Duration => _asset == null ? 0f : _asset.Duration;

        /// <summary>当前循环设置。Loop setting.</summary>
        public bool Loop => _loop;

        /// <summary>当前速度设置。Speed setting.</summary>
        public float Speed => _speed;

        /// <summary>当前 Act（预览目标为 null 时仍可校验 Act 级问题）。The Act being previewed.</summary>
        public ActAsset Asset => _asset;

        /// <summary>当前预览目标：当前活动专用 ACT 场景里的真实 GameObject；无目标时为 null。The real target GameObject, or null.</summary>
        public GameObject Target => _target;

        /// <summary>当前轮正在使用的 <see cref="ActRunner"/>（临时挂载或复用已有）；无未结束轮/已清理后为 null。</summary>
        public ActRunner Runner => _runner;

        /// <summary>当前目标上的 Runner 是否为预览临时挂载（停止/清理后移除）。Whether the runner was added temporarily by preview.</summary>
        public bool RunnerIsTemporary => _runnerIsTemporary;

        /// <summary>专用 ACT 场景当前是否已加载且为活动场景（由 <see cref="SyncDedicatedSceneState"/> 与真实活动场景保持同步）。</summary>
        public bool IsDedicatedSceneActive => _rounds.IsDedicatedSceneActive;

        /// <summary>
        /// 当前是否处于 Play 域（Unity 真实 Play 中由 <see cref="ActRunner"/> 的 PlayerLoop <c>Update/FixedUpdate</c> 驱动，
        /// 窗口时钟只同步时间/刷新 UI，绝不再次手动 Tick）。进入 Play / 退出 Play 由窗口调用 <see cref="EnterPlay"/> / <see cref="ExitPlay"/>。
        /// </summary>
        public bool IsPlayDomain => _rounds.Domain == ActPreviewDomain.Play;

        /// <summary>本轮是否仍未结束（自然播完/失败后仍为 true；只有 Stop 等结束动作才为 false）。</summary>
        public bool IsRoundOpen => _rounds.IsRoundOpen;

        /// <summary>本轮是否仍保留轮初基线（与 <see cref="IsRoundOpen"/> 同义）。</summary>
        public bool HasBaseline => _rounds.HasBaseline;

        /// <summary>轮次序号：每开始新一轮递增（从 1 起），结束本轮后保留最后值、永不复用。</summary>
        public int RoundSerial => _rounds.RoundSerial;

        /// <summary>本轮内求值器瞬时阶段（Playing/Paused/Completed/Failed/Stopped）。</summary>
        public ActPreviewPlaybackPhase PlaybackPhase => _rounds.PlaybackPhase;

        /// <summary>校验问题（以当前真实目标为目标；无目标时为目标为 null 的 Act 级校验）。Current problems.</summary>
        public IReadOnlyList<ActProblem> Problems => _problems;

        /// <summary>预览事件日志（按发生顺序，最多 <see cref="MaxEventLogEntries"/> 条）。Visible preview event log.</summary>
        public IReadOnlyList<ActPreviewEventEntry> Events => _events;

        /// <summary>事件日志版本号；每变一次递增，UI 用它判断是否重建日志列表。Monotonic log version.</summary>
        public int LogVersion => _logVersion;

        /// <summary>是否已释放。Whether disposed.</summary>
        public bool IsDisposed => _disposed;

        /// <summary>最近一次被拒绝的操作原因（例如 Play/Scrub/无效目标被拒）。Last rejected action reason.</summary>
        public string LastActionMessage => _lastActionMessage;

        /// <summary>最近一次运行/准备失败的可读原因；成功后清空。Last runtime/prepare error reason.</summary>
        public string ErrorReason => _errorReason;

        /// <summary>是否预览门禁通过（场景活动、有 Act、无阻塞校验 Error、已选目标）。Whether the preview gate passes.</summary>
        public bool CanPreview => GateReason == null && !_disposed;

        /// <summary>当前不能预览的原因；可预览时为 null。Reason the preview is blocked, or null.</summary>
        public string GateReason
        {
            get
            {
                if (_disposed)
                {
                    return "预览已关闭。";
                }

                if (!_rounds.IsDedicatedSceneActive)
                {
                    if (Application.isPlaying || _rounds.Domain == ActPreviewDomain.Play)
                    {
                        return "当前处于 Unity Play 模式，但活动场景不是专用 ACT 场景：窗口不会驱动其他场景对象；请退出 Play 后在专用 ACT 场景中开始预览。";
                    }

                    return "专用 ACT 场景未加载或不是当前活动场景：请先点击「进入 ACT 预览场景」进入专用场景后再选择目标并预览。";
                }

                if (_asset == null)
                {
                    return "未打开 Act，无法预览。";
                }

                if (HasBlockingError(_problems))
                {
                    return ActEditorValidation.BuildBlockReason(_problems);
                }

                if (_target == null)
                {
                    return "未选择预览目标：请在「预览目标」字段选择当前活动专用 ACT 场景中的 GameObject。";
                }

                if (_rounds.Domain == ActPreviewDomain.Play && !_target.activeInHierarchy)
                {
                    return "Play 模式预览要求目标处于激活状态（inactive 对象不会被真实 Unity 的生命周期驱动）：请在 Play 中选择激活的预览目标。";
                }

                return null;
            }
        }

        /// <summary>
        /// 未进入专用场景/未打开 Act/未选目标/被阻塞时的引导文案；可操作时返回 null。
        /// Guidance text when the preview needs a dedicated scene/target/Act or is blocked; null when ready.
        /// </summary>
        public string Guidance
        {
            get
            {
                if (_disposed)
                {
                    return null;
                }

                if (!_rounds.IsDedicatedSceneActive)
                {
                    if (Application.isPlaying || _rounds.Domain == ActPreviewDomain.Play)
                    {
                        return "当前处于 Unity Play 模式，但活动场景不是专用 ACT 场景：请退出 Play 后在专用 ACT 场景里预览。";
                    }

                    return "请先点击「进入 ACT 预览场景」进入专用 ACT 场景后再选择目标并预览。";
                }

                if (_asset == null)
                {
                    return "未打开 Act：在左侧文件列表选择或新建 Act 后即可预览。";
                }

                if (HasBlockingError(_problems))
                {
                    return "✗ 预览已禁用：" + ActEditorValidation.BuildBlockReason(_problems);
                }

                if (_target == null)
                {
                    return "未选择预览目标：在「预览目标」中选择当前活动专用 ACT 场景里的 GameObject（含场景内 Prefab 实例）。";
                }

                if (_rounds.PlaybackPhase == ActPreviewPlaybackPhase.Failed && !string.IsNullOrEmpty(_errorReason))
                {
                    return "✗ 预览失败：" + _errorReason;
                }

                return null;
            }
        }

        /// <summary>是否存在阻塞整条预览的 Error（Act 范围的结构/全局错误）。节点局部 Error 只跳过该节点，不阻塞。</summary>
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

        // ------------------------------------------------------------------ 配置 / 目标 / Act

        /// <summary>为之后开始的会话注入加载器（测试 fake 或宿主自定义）；传 null 恢复默认加载器入口。不开始任何会话/轮。</summary>
        public void SetAssetLoader(IAssetLoader loader)
        {
            _injectedLoader = loader;
        }

        /// <summary>
        /// 切换当前 Act：经轮次模型 ChangeAct 先结束并还原旧轮、清临时设施、时间归 0（目标若仍在当前专用场景则保留），
        /// 再换引用并按新资产校验。同一引用走 <see cref="NotifyAssetEdited"/>；传 null 清空 Act。不修改资产。
        /// </summary>
        public void SetAsset(ActAsset asset)
        {
            if (_disposed)
            {
                return;
            }

            SyncDedicatedSceneState();

            if (ReferenceEquals(_asset, asset) && asset != null)
            {
                NotifyAssetEdited(asset);
                return;
            }

            var newToken = ActToken(asset);
            var targetStillValid = _target != null && IsTargetInActiveDedicatedScene(_target);
            var decision = _rounds.ChangeAct(newToken, targetStillValid);
            if (decision.IsAccepted)
            {
                Execute(decision);
                if (!targetStillValid)
                {
                    _target = null;
                }

                _asset = asset;
                _lastAssetSignature = asset == null ? null : Sign(asset);
                _errorReason = null;
                _lastActionMessage = null;
                _time = 0f;
                _evaluationStarted = false;
                ClearEventLogInternal();
                ValidateCurrent();
            }
            else
            {
                _asset = asset;
                _lastAssetSignature = asset == null ? null : Sign(asset);
                _errorReason = null;
                ValidateCurrent();
            }

            RaiseChanged();
        }

        /// <summary>
        /// 窗口在每次校验/刷新时通知控制器：同一 Act 数据签名变化时按最新数据重建会话（不保留半旧规划）：
        /// 新数据有阻塞 Error → 结束并还原本轮（保留目标）、时间 0、转阻塞；通过 → 保持本轮与原基线，停旧会话并在原时间
        /// （钳制到新时长）按新数据重启会话（原来暂停保持暂停、原来播放继续），不重取基线。无轮时只重校验。
        /// </summary>
        public void NotifyAssetEdited(ActAsset asset)
        {
            if (_disposed)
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

            var hadBlocking = HasBlockingError(_problems);
            var previousCount = _problems.Count;
            ValidateCurrent();
            var nowBlocking = HasBlockingError(_problems);
            if (nowBlocking && _rounds.IsRoundOpen)
            {
                StopRoundBecauseBlocked();
                return;
            }

            if (nowBlocking != hadBlocking || previousCount != _problems.Count)
            {
                RaiseChanged();
            }
        }

        /// <summary>
        /// 选择/切换预览目标（仅接受当前活动专用 ACT 场景里的 GameObject，含场景内 Prefab 实例）。
        /// 传 null 走清目标规则。无效赋值被拒绝：不改旧目标、不结束/不还原当前有效轮、不动时间，原因写入
        /// <see cref="LastActionMessage"/>。选另一个有效目标时经轮次模型先结束并还原旧目标、时间归 0；新目标到其首个
        /// 有效播放/擦洗才取基线。仅选目标不取基线、不写目标。
        /// </summary>
        public bool SetTarget(GameObject target)
        {
            if (_disposed)
            {
                return false;
            }

            SyncDedicatedSceneState();

            if (target == null)
            {
                return ClearTarget();
            }

            if (!TryValidateTarget(target, out var reason))
            {
                var rejected = _rounds.RejectTargetAssignment(reason);
                _lastActionMessage = rejected.Reason ?? reason;
                RaiseChanged();
                return false;
            }

            var token = TargetToken(target);
            if (string.Equals(_rounds.TargetToken, token, StringComparison.Ordinal) && ReferenceEquals(_target, target))
            {
                return true;
            }

            var decision = _rounds.SelectTarget(token);
            if (decision.IsRejected)
            {
                _lastActionMessage = decision.Reason;
                RaiseChanged();
                return false;
            }

            if (decision.IsUnchanged)
            {
                return true;
            }

            Execute(decision);
            // 命令执行完才替换真实引用：RestoreBaseline 仍作用于旧目标；ClearTarget 命令不会在 SelectTarget 出现。
            _target = target;
            _time = 0f;
            _evaluationStarted = false;
            _errorReason = null;
            _lastActionMessage = null;
            ClearEventLogInternal();
            ValidateCurrent();
            RaiseChanged();
            return true;
        }

        /// <summary>
        /// 清空预览目标：有未结束本轮时先结束、清理临时设施、按基线还原旧目标、时间归 0、再清目标；空闲有目标时只归零并清目标；
        /// 无目标时幂等空操作。保留当前 Act。
        /// </summary>
        public bool ClearTarget()
        {
            if (_disposed)
            {
                return false;
            }

            SyncDedicatedSceneState();

            var decision = _rounds.ClearTarget();
            if (!decision.IsAccepted)
            {
                return false;
            }

            Execute(decision);
            _target = null;
            _time = 0f;
            _evaluationStarted = false;
            _errorReason = null;
            _lastActionMessage = null;
            ClearEventLogInternal();
            ValidateCurrent();
            RaiseChanged();
            return true;
        }

        // ------------------------------------------------------------------ 结束/切换入口（09：全部真实入口共用的收口）

        /// <summary>
        /// 专用 ACT 场景路径被有效修改前的收口入口（06 的窗口路径设置入口使用）：经轮次模型
        /// <see cref="ActPreviewRoundModel.ChangeScenePath"/> 结束并还原本轮、清理临时设施、时间归 0、清空目标并标记场景
        /// 非活动，保留当前 Act；旧路径下已加载的场景留在原地但不再被认作专用场景。无轮/无目标且已非活动时幂等空操作。
        /// 本方法不修改设置资产本身（调用方在确认有效且将生效前调用；直接改设置后的下一次 Sync 也会检测路径变化并收口）。
        /// </summary>
        public bool ChangeScenePath()
        {
            if (_disposed)
            {
                return false;
            }

            var decision = _rounds.ChangeScenePath();
            if (!decision.IsAccepted)
            {
                return false;
            }

            Execute(decision);
            FinishCloseoutState();
            ClearEventLogInternal();
            ValidateCurrent();
            RaiseChanged();
            return true;
        }

        /// <summary>
        /// 切走专用 ACT 场景（另一个场景成为活动场景）。经轮次模型 LeaveDedicatedScene 结束并还原旧轮、清理临时设施、
        /// 时间归 0、清空目标、保留当前 Act；重复调用/已非活动时幂等空操作。真实场景事件由窗口接线；也可直接用于测试或宿主。
        /// </summary>
        public bool LeaveDedicatedScene()
        {
            if (_disposed)
            {
                return false;
            }

            var decision = _rounds.LeaveDedicatedScene();
            if (!decision.IsAccepted)
            {
                return false;
            }

            Execute(decision);
            FinishCloseoutState();
            ClearEventLogInternal();
            ValidateCurrent();
            RaiseChanged();
            return true;
        }

        /// <summary>
        /// 关闭/卸载专用 ACT 场景（场景仍有效可写时调用，如 <c>EditorSceneManager.sceneClosing</c>）：经轮次模型
        /// CloseDedicatedScene 先结束并还原旧轮（时机早于场景卸载，目标根仍可写）、清理临时设施、时间归 0、清空目标、保留当前 Act。
        /// 之后场景卸载/活动切换事件再走幂等 <see cref="SyncDedicatedSceneState"/> 即可。重复调用幂等。
        /// </summary>
        public bool CloseDedicatedScene()
        {
            if (_disposed)
            {
                return false;
            }

            var decision = _rounds.CloseDedicatedScene();
            if (!decision.IsAccepted)
            {
                return false;
            }

            Execute(decision);
            FinishCloseoutState();
            ClearEventLogInternal();
            ValidateCurrent();
            RaiseChanged();
            return true;
        }

        /// <summary>
        /// 关闭窗口入口（窗口 <c>OnDisable</c> 等）：经轮次模型 CloseWindow 结束并还原本轮、清理临时设施（临时 Runner 移除/
        /// 已有 Runner 接管撤销）、时间归 0、清空目标，保留当前 Act；并无条件做一次幂等兜底清理（即使模型返回 Unchanged）。
        /// </summary>
        public bool CloseWindow()
        {
            return CloseOutWindow(ActPreviewRoundAction.CloseWindow);
        }

        /// <summary>正常脚本重载入口（<c>AssemblyReloadEvents.beforeAssemblyReload</c>）：与关窗相同的同步收口（结束并还原、
        /// 清理临时设施、时间归 0、清空目标、保留当前 Act），不做保存/资产刷新/弹窗；重复调用幂等。</summary>
        public bool ReloadScripts()
        {
            return CloseOutWindow(ActPreviewRoundAction.ReloadScripts);
        }

        /// <summary>清理窗口入口（Dispose / 异常路径）：与关窗相同的收口，并无条件幂等清理残留预览设施。</summary>
        public bool CleanupWindow()
        {
            return CloseOutWindow(ActPreviewRoundAction.CleanupWindow);
        }

        private bool CloseOutWindow(ActPreviewRoundAction action)
        {
            if (_disposed)
            {
                return false;
            }

            ActPreviewRoundDecision decision;
            switch (action)
            {
                case ActPreviewRoundAction.CloseWindow:
                    decision = _rounds.CloseWindow();
                    break;
                case ActPreviewRoundAction.ReloadScripts:
                    decision = _rounds.ReloadScripts();
                    break;
                case ActPreviewRoundAction.CleanupWindow:
                    decision = _rounds.CleanupWindow();
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(action), "未知的关窗/清理动作：" + action);
            }

            if (decision.IsAccepted)
            {
                Execute(decision);
            }

            // 无条件兜底：模型认为无轮无目标（Unchanged）时也要释放可能残留的临时 Runner/接管/订阅/基线。
            ReleasePreviewFacilities();
            _time = 0f;
            _evaluationStarted = false;
            _hasPendingApply = false;
            _errorReason = null;
            ClearEventLogInternal();
            ValidateCurrent();
            RaiseChanged();
            return decision.IsAccepted;
        }

        /// <summary>
        /// 进入 Play 域前的域中性入口（ticket 10 在 <c>playModeStateChanged</c>/进入 Play 前调用；09 不实现真实 Play 申请/进入）：
        /// EditMode 下若本轮未结束，先结束会话、清理临时设施、按基线还原目标根、时间归 0、清日志，并保留目标选择；然后切到 Play 域。
        /// 仅选目标/无轮时只切域并保留目标，不取基线、不还原、不自动开始播放。
        /// </summary>
        public bool EnterPlay()
        {
            if (_disposed)
            {
                return false;
            }

            SyncDedicatedSceneState();
            var decision = _rounds.EnterPlay();
            if (!decision.IsAccepted)
            {
                return false;
            }

            var hadRound = decision.HasCommand(ActPreviewRoundCommand.EndRound);
            Execute(decision);
            _hasPendingApply = false;
            _errorReason = null;
            _lastActionMessage = null;
            if (hadRound)
            {
                _time = 0f;
                _evaluationStarted = false;
                ClearEventLogInternal();
            }

            ValidateCurrent();
            RaiseChanged();
            return true;
        }

        /// <summary>
        /// 退出 Play 域的域中性收口入口（ticket 10 在退出 Play 后调用；09 不实现真实 Play 退出）：无论此前是否播放/暂停/自然播完，
        /// 都按模型 ExitPlay 结束 Play 域内的本轮（不套快照还原，Unity 退出 Play 自己回滚场景）、清理临时设施、时间归 0、清日志；
        /// 目标若仍是专用场景里存在的同一对象（<paramref name="targetStillValid"/>）则保留，否则清空；不自动再播、不取基线。
        /// 当前不在 Play 域时幂等空操作（不结束/不还原已有 EditMode 轮）。
        /// </summary>
        public bool ExitPlay(bool targetStillValid = true)
        {
            if (_disposed)
            {
                return false;
            }

            var decision = _rounds.ExitPlay(targetStillValid);
            if (!decision.IsAccepted)
            {
                return false;
            }

            Execute(decision);
            if (!targetStillValid)
            {
                _target = null;
            }

            _time = 0f;
            _evaluationStarted = false;
            _hasPendingApply = false;
            _errorReason = null;
            _lastActionMessage = null;
            ClearEventLogInternal();
            ValidateCurrent();
            RaiseChanged();
            return true;
        }

        private bool TryValidateTarget(GameObject target, out string reason)
        {
            reason = null;
            if (target == null)
            {
                reason = "预览目标为空。";
                return false;
            }

            if (EditorUtility.IsPersistent(target) || AssetDatabase.Contains(target))
            {
                reason = "Project 中的 Prefab/资产不能作为预览目标：请把对象放进专用 ACT 场景并拖入场景实例。";
                return false;
            }

            if (!target.scene.IsValid() || EditorSceneManager.IsPreviewScene(target.scene))
            {
                reason = "预览目标不在有效的场景中（预览场景/Prefab 预览对象不能作为预览目标）。";
                return false;
            }

            if (!ActPreviewSceneService.TryGetActiveDedicatedScene(out var activeScene))
            {
                reason = "专用 ACT 场景未加载或不是当前活动场景：请先点击「进入 ACT 预览场景」后再选择预览目标。";
                return false;
            }

            if (target.scene.handle != activeScene.handle)
            {
                reason = "只能选择当前活动专用 ACT 场景里的 GameObject（其他场景对象和 Project 中的 Prefab 资产不能作为预览目标，当前目标保持不变）。";
                return false;
            }

            return true;
        }

        private static bool IsTargetInActiveDedicatedScene(GameObject target)
        {
            if (target == null)
            {
                return false;
            }

            if (!ActPreviewSceneService.TryGetActiveDedicatedScene(out var scene))
            {
                return false;
            }

            return target.scene.IsValid() && target.scene.handle == scene.handle;
        }

        // ------------------------------------------------------------------ 播放控制

        /// <summary>
        /// 播放/继续/完成态重播。无未结束本轮时：先取本轮基线（真实目标根完整可序列化状态）再开轮，从 0 推进；
        /// 暂停中：继续（同一轮、原基线、不归零）；自然播完/失败后：同一轮从 0 重播（不重取基线、不还原）；正在播放时幂等。
        /// 门禁拒绝（未进入/未选目标/未打开 Act/阻塞 Error）不开始轮、不改旧状态。
        /// </summary>
        public bool Play()
        {
            if (_disposed)
            {
                return false;
            }

            SyncDedicatedSceneState();
            EnsureAssetCurrent();

            var gate = BuildActionGate();
            var beforeOpen = _rounds.IsRoundOpen;
            var beforePhase = _rounds.PlaybackPhase;
            var decision = _rounds.Play(gate);
            if (decision.IsRejected)
            {
                _lastActionMessage = decision.Reason;
                RaiseChanged();
                return false;
            }

            if (decision.IsUnchanged)
            {
                // 正在播放时重复播放：幂等保持（不取基线、不归零、不清日志）。
                return beforeOpen && beforePhase == ActPreviewPlaybackPhase.Playing;
            }

            _lastActionMessage = null;
            var ok = true;
            if (!beforeOpen)
            {
                Execute(decision); // CaptureBaseline → StartRound
                ok = _runner != null && _runner.State != ActRunnerState.Error;
            }
            else
            {
                Execute(decision); // Paused: KeepRound；Completed/Failed: KeepRound → ResetTimeToZero
                if (beforePhase == ActPreviewPlaybackPhase.Paused)
                {
                    ok = ResumeRunnerSession();
                }
                else
                {
                    ClearEventLogInternal();
                    ok = RestartRunnerSessionFromZero();
                }
            }

            AdoptRunnerProblems();
            if (_runner != null)
            {
                _time = _runner.CurrentTime;
            }

            RaiseChanged();
            return ok;
        }

        /// <summary>暂停：仅本轮正在播放（非 Preparing）时生效；保持本轮与原基线，不归零、不还原。</summary>
        public bool Pause()
        {
            if (_disposed)
            {
                return false;
            }

            SyncDedicatedSceneState();
            EnsureAssetCurrent();

            if (!_rounds.IsRoundOpen || _rounds.PlaybackPhase != ActPreviewPlaybackPhase.Playing)
            {
                return false;
            }

            if (_runner != null && _runner.State == ActRunnerState.Preparing)
            {
                // 与旧预览一致：异步准备阶段忽略暂停（就绪后才进入可暂停的 Playing）。
                return false;
            }

            var decision = _rounds.Pause();
            if (!decision.IsAccepted)
            {
                return false;
            }

            Execute(decision);
            if (_runner != null)
            {
                if (_runner.State == ActRunnerState.Playing)
                {
                    _runner.Pause();
                }

                _time = _runner.CurrentTime;
            }

            RaiseChanged();
            return true;
        }

        /// <summary>
        /// 停止：仅本轮未结束时生效。按序结束会话 → 清理临时设施（退订/移除临时 Runner/撤销接管）→ 按本轮基线还原目标根 →
        /// 时间归 0 → 保留目标；目标与 Act 保留，下一轮首次有效动作才重新取基线。重复停止/无轮停止幂等。
        /// </summary>
        public bool Stop()
        {
            if (_disposed)
            {
                return false;
            }

            SyncDedicatedSceneState();
            EnsureAssetCurrent();

            var decision = _rounds.Stop();
            if (!decision.IsAccepted)
            {
                return false;
            }

            Execute(decision);
            _time = 0f;
            _evaluationStarted = false;
            _errorReason = null;
            _lastActionMessage = null;
            ClearEventLogInternal();
            ValidateCurrent();
            RaiseChanged();
            return true;
        }

        /// <summary>设置循环开关：立即作用于当前 Runner（若在轮中），并作为后续轮设置；不开始轮、不取基线、不切轮。</summary>
        public void SetLoop(bool loop)
        {
            if (_disposed)
            {
                return;
            }

            SyncDedicatedSceneState();
            _loop = loop;
            if (_rounds.IsRoundOpen)
            {
                var decision = _rounds.SetLoop(loop);
                if (decision.IsAccepted)
                {
                    Execute(decision);
                }
            }

            // 只有本轮未结束时才把循环/速度写进 Runner（临时或已接管）；尚未开始的预览设置只保存在控制器，
            // 不得提前篡改目标上已有 ActRunner 的 Inspector 原值（接管在首个有效动作时才记录/应用）。
            if (_runner != null && _rounds.IsRoundOpen)
            {
                _runner.Loop = loop;
            }

            RaiseChanged();
        }

        /// <summary>设置速度倍率（钳制到 [0.1, 8]；NaN/无穷回退 1）：立即作用于当前 Runner，并作为后续轮设置；不开始轮、不取基线。</summary>
        public void SetSpeed(float speed)
        {
            if (_disposed)
            {
                return;
            }

            SyncDedicatedSceneState();
            if (float.IsNaN(speed) || float.IsInfinity(speed))
            {
                speed = 1f;
            }

            _speed = Mathf.Clamp(speed, MinSpeed, MaxSpeed);
            if (_rounds.IsRoundOpen)
            {
                var decision = _rounds.SetSpeed(_speed);
                if (decision.IsAccepted)
                {
                    Execute(decision);
                }
            }

            if (_runner != null && _rounds.IsRoundOpen)
            {
                _runner.Speed = _speed;
            }

            RaiseChanged();
        }

        /// <summary>
        /// 编辑预览的擦洗：立即把真实目标求值到目标时间（钳制 0..Duration）。无未结束本轮时先取基线开轮（暂停态停在目标时间）；
        /// 本轮已开（含完成/失败态）保持同一轮与原基线，不重取、不还原。只把本次从旧时间到新时间真正越过的
        /// 事件键边界写入日志（反向擦洗同样记录并标反向），不重放历史、不调用业务订阅者。
        /// </summary>
        public bool ScrubTo(float time)
        {
            if (_disposed)
            {
                return false;
            }

            SyncDedicatedSceneState();
            EnsureAssetCurrent();

            var gate = BuildActionGate();
            if (gate.IsBlocked || !_rounds.IsDedicatedSceneActive || _target == null || _asset == null)
            {
                var rejected = _rounds.Scrub(gate);
                _lastActionMessage = rejected.Reason;
                RaiseChanged();
                return false;
            }

            var duration = Duration;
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
                _lastActionMessage = "当前 Act 时长为 0，没有可擦洗的内容。";
                RaiseChanged();
                return false;
            }

            var oldPhase = _rounds.PlaybackPhase;
            var oldTime = _time;
            var wasEvaluated = _evaluationStarted;
            var beforeOpen = _rounds.IsRoundOpen;

            var decision = _rounds.Scrub(gate);
            if (!decision.IsAccepted)
            {
                _lastActionMessage = decision.Reason;
                RaiseChanged();
                return false;
            }

            _lastActionMessage = null;
            var wasPlaying = oldPhase == ActPreviewPlaybackPhase.Playing;
            var includeAtFrom = !wasEvaluated;

            if (!beforeOpen)
            {
                _time = 0f;
                _evaluationStarted = false;
                Execute(decision); // CaptureBaseline → StartRound
                var runner = _runner;
                if (runner == null)
                {
                    return false;
                }

                if (runner.State == ActRunnerState.Error)
                {
                    AdoptRunnerProblems();
                    return false;
                }

                if (runner.State == ActRunnerState.Playing)
                {
                    runner.Pause();
                    if (!runner.Seek(time, false))
                    {
                        AdoptRuntimeFailure();
                        return false;
                    }

                    AdoptRunnerProblems();
                    _time = runner.CurrentTime;
                    _evaluationStarted = true;
                    LogScrubCrossings(oldTime, _time, includeAtFrom, wasPlaying);
                    RaiseChanged();
                    return true;
                }

                if (runner.State == ActRunnerState.Preparing)
                {
                    SetPendingApply(time, oldTime, includeAtFrom, true, false);
                    RaiseChanged();
                    return true;
                }

                // 空 Act 在 Play 内同步完成（时长 <= 0 已提前拒绝）；其它同步终态按失败处理。
                AdoptRunnerProblems();
                RaiseChanged();
                return false;
            }

            // 本轮已开：KeepRound，不重取基线、不还原。
            Execute(decision);
            var live = _runner;
            if (live == null)
            {
                return false;
            }

            if (live.State == ActRunnerState.Preparing || live.State == ActRunnerState.Idle || live.State == ActRunnerState.Error)
            {
                // 取消/结束旧会话（旧准备或完成/失败态的旧会话），用同一 Runner 按新数据新开一次会话；仍是同一轮、原基线。
                if (live.State == ActRunnerState.Preparing)
                {
                    live.Stop();
                }

                var played = live.Play(_asset);
                AdoptRunnerProblems();
                if (!played || live.State == ActRunnerState.Error)
                {
                    AdoptRuntimeFailure();
                    return false;
                }
            }

            if (live.State == ActRunnerState.Playing)
            {
                live.Pause();
            }

            if (live.State == ActRunnerState.Paused)
            {
                if (!live.Seek(time, false))
                {
                    AdoptRuntimeFailure();
                    return false;
                }

                AdoptRunnerProblems();
                _time = live.CurrentTime;
                _evaluationStarted = true;
                LogScrubCrossings(oldTime, _time, includeAtFrom, wasPlaying);
                RaiseChanged();
                return true;
            }

            if (live.State == ActRunnerState.Preparing)
            {
                SetPendingApply(time, oldTime, includeAtFrom, true, false);
                RaiseChanged();
                return true;
            }

            AdoptRunnerProblems();
            RaiseChanged();
            return false;
        }

        /// <summary><see cref="ScrubTo(float)"/> 的别名（播放头擦洗语义一致）。Alias of <see cref="ScrubTo(float)"/>.</summary>
        public bool Seek(float time) => ScrubTo(time);

        /// <summary>推进一帧预览时间（仅本轮 Playing 且 Runner 正在播放时有效）；不会取基线、还原或重建。</summary>
        public void Tick(float deltaTime)
        {
            if (_disposed || _rounds.PlaybackPhase != ActPreviewPlaybackPhase.Playing)
            {
                return;
            }

            var runner = _runner;
            if (runner == null || runner.State != ActRunnerState.Playing)
            {
                return;
            }

            if (_rounds.Domain == ActPreviewDomain.Play && Application.isPlaying)
            {
                // Play 域由真实 PlayerLoop（ActRunner.Update/FixedUpdate，AutoUpdate=true）驱动：这里只读同步时间，
                // 绝不再次调用 runner.Tick，避免双驱动。窗口时钟/外部调用 Tick 都走这一只读分支。
                _time = runner.CurrentTime;
                return;
            }

            if (float.IsNaN(deltaTime) || deltaTime < 0f)
            {
                deltaTime = 0f;
            }

            runner.Tick(deltaTime);
            _evaluationStarted = true;
            AdoptRunnerProblems();

            if (_runner == null)
            {
                return;
            }

            if (_runner.State == ActRunnerState.Error)
            {
                AdoptRuntimeFailure();
                return;
            }

            _time = _runner.CurrentTime;
            RaiseChanged();
        }

        /// <summary>
        /// 由窗口的真实编辑器时钟回调调用（<c>EditorApplication.update</c>）：先同步专用场景活动状态，EditMode 下把真实流逝
        /// 秒数喂给 <see cref="Tick"/>（仅本轮 Playing）。
        /// </summary>
        public void EditorUpdate(float realDeltaSeconds)
        {
            if (_disposed)
            {
                return;
            }

            SyncDedicatedSceneState();
            if (_rounds.Domain == ActPreviewDomain.Play && Application.isPlaying)
            {
                SyncPlayDomainTimeFromRunner();
                return;
            }

            if (_rounds.PlaybackPhase == ActPreviewPlaybackPhase.Playing)
            {
                Tick(realDeltaSeconds);
            }
        }

        /// <summary>
        /// Play 域只读同步：从真实 <see cref="ActRunner"/> 读当前时间刷新读数（不推进 Runner、不分配、不扫场景）。
        /// 自然播完/失败由 Runner 事件更新阶段与时间；此处只覆盖 Playing/Paused 的连续时间。
        /// </summary>
        private void SyncPlayDomainTimeFromRunner()
        {
            if (_rounds.PlaybackPhase != ActPreviewPlaybackPhase.Playing && _rounds.PlaybackPhase != ActPreviewPlaybackPhase.Paused)
            {
                return;
            }

            var runner = _runner;
            if (runner == null)
            {
                return;
            }

            var time = runner.CurrentTime;
            if (float.IsNaN(time) || Mathf.Abs(time - _time) < 1e-5f)
            {
                return;
            }

            _time = time;
            RaiseChanged();
        }

        /// <summary>
        /// 读取真实活动场景并与轮次模型的专用场景活动状态对齐：进入/切走/关闭专用场景时分别经模型
        /// <see cref="ActPreviewRoundModel.EnterDedicatedScene"/> 或 <see cref="ActPreviewRoundModel.LeaveDedicatedScene"/>
        /// 执行其命令（切走时结束并还原、归零、清目标、保留 Act）。同时把已销毁或已移出活动专用场景的目标按清目标收口。
        /// 返回是否发生了变化。幂等且只在状态变化时执行命令。
        /// </summary>
        public bool SyncDedicatedSceneState()
        {
            if (_disposed)
            {
                return false;
            }

            var changed = false;

            // 路径变化兜底：即使调用方直接改 ActEditorSettings（未先经 ChangeScenePath 入口），下一次 Sync 也能识别
            // 生效路径变化并走模型的 ChangeScenePath（结束并还原旧轮、清理临时设施、归零、清目标、保留 Act、场景失活）。
            var currentPath = ActPreviewSceneService.GetDedicatedScenePath();
            if (!string.Equals(currentPath, _dedicatedScenePath, StringComparison.OrdinalIgnoreCase))
            {
                _dedicatedScenePath = currentPath;
                var pathDecision = _rounds.ChangeScenePath();
                if (pathDecision.IsAccepted)
                {
                    Execute(pathDecision);
                    FinishCloseoutState();
                    ClearEventLogInternal();
                    ValidateCurrent();
                    RaiseChanged();
                    changed = true;
                }
            }

            var active = ActPreviewSceneService.IsDedicatedSceneActive;
            if (active != _rounds.IsDedicatedSceneActive)
            {
                var decision = active ? _rounds.EnterDedicatedScene() : _rounds.LeaveDedicatedScene();
                if (decision.IsAccepted)
                {
                    Execute(decision);
                    FinishCloseoutState();
                    ClearEventLogInternal();
                    ValidateCurrent();
                    RaiseChanged();
                    changed = true;
                }
            }

            if (_rounds.TargetToken != null && (_target == null || !IsTargetInActiveDedicatedScene(_target)))
            {
                var decision = _rounds.ClearTarget();
                if (decision.IsAccepted)
                {
                    Execute(decision);
                    _target = null;
                    FinishCloseoutState();
                    _lastActionMessage = "预览目标已销毁或已移出当前活动专用 ACT 场景，已清空目标。";
                    ClearEventLogInternal();
                    ValidateCurrent();
                    RaiseChanged();
                    changed = true;
                }
            }

            return changed;
        }

        /// <summary>结束/离场类决策执行后的统一瞬时状态复位（不写目标、不清 Act/目标引用——引用由命令决定）。</summary>
        private void FinishCloseoutState()
        {
            _time = 0f;
            _evaluationStarted = false;
            _hasPendingApply = false;
            _errorReason = null;
            _lastActionMessage = null;
        }

        /// <summary>清空可见事件日志（UI「清空日志」按钮）；不修改 Act 数据。</summary>
        public void ClearEventLog()
        {
            if (_disposed)
            {
                return;
            }

            ClearEventLogInternal();
            RaiseChanged();
        }

        /// <summary>
        /// 彻底释放：经轮次模型 CleanupWindow 结束并还原本轮（有轮时）、清理临时 Runner/接管/订阅、归零、清目标，并兜底清理
        /// 可能残留的临时设施；幂等。窗口关闭、脚本重载、异常路径调用。
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                SyncDedicatedSceneState();
                var decision = _rounds.CleanupWindow();
                if (decision.IsAccepted)
                {
                    Execute(decision);
                }

                // 无条件幂等兜底：即使模型认为无轮无目标（Unchanged），也撤销预览自己的订阅、移除临时 Runner、
                // 还原已有 Runner 接管设置/补写重建实例，并按仍保留的基线（若有）做最后一次还原。
                ReleasePreviewFacilities();
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ActPreviewController] 释放预览时发生异常：" + exception.Message);
            }
            finally
            {
                _hasPendingApply = false;
                _target = null;
                _asset = null;
                _runner = null;
                _baseline = null;
                _runnerIsTemporary = false;
                _runnerTakenOver = false;
                _runnerTakeover = default(RunnerTakeover);
                _problems.Clear();
                _events.Clear();
                _logVersion++;
                _lastActionMessage = null;
                _errorReason = null;
                _time = 0f;
                _evaluationStarted = false;
                _disposed = true;
            }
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

            var target = _target != null ? _target : null;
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

        private ActPreviewActionGate BuildActionGate()
        {
            if (HasBlockingError(_problems))
            {
                return ActPreviewActionGate.Blocked(ActEditorValidation.BuildBlockReason(_problems));
            }

            return ActPreviewActionGate.Allowed;
        }

        private void HandleAssetMutated(string newSignature)
        {
            _lastAssetSignature = newSignature;
            var wasOpen = _rounds.IsRoundOpen;
            var oldPhase = _rounds.PlaybackPhase;
            var oldTime = _time;

            ValidateCurrent();
            if (HasBlockingError(_problems))
            {
                if (wasOpen)
                {
                    var stopDecision = _rounds.Stop();
                    if (stopDecision.IsAccepted)
                    {
                        Execute(stopDecision);
                    }

                    _time = 0f;
                    _evaluationStarted = false;
                    ClearEventLogInternal();
                }

                _hasPendingApply = false;
                _errorReason = null;
                _lastActionMessage = null;
                ValidateCurrent();
                RaiseChanged();
                return;
            }

            if (!wasOpen)
            {
                _hasPendingApply = false;
                _errorReason = null;
                RaiseChanged();
                return;
            }

            if (oldPhase != ActPreviewPlaybackPhase.Playing && oldPhase != ActPreviewPlaybackPhase.Paused)
            {
                // 自然播完/失败/已停止的轮没有活跃的求值会话需要按新数据重建：只更新校验与门禁。
                _hasPendingApply = false;
                _errorReason = null;
                RaiseChanged();
                return;
            }

            var wasPaused = oldPhase == ActPreviewPlaybackPhase.Paused;
            var runner = _runner;
            if (runner == null)
            {
                RaiseChanged();
                return;
            }

            var clamped = Mathf.Clamp(oldTime, 0f, Mathf.Max(0f, Duration));
            ClearEventLogInternal();
            _hasPendingApply = false;
            _time = 0f;
            _evaluationStarted = false;
            _errorReason = null;

            if (runner.State != ActRunnerState.Idle)
            {
                runner.Stop();
            }

            var played = runner.Play(_asset);
            AdoptRunnerProblems();
            if (!played || runner.State == ActRunnerState.Error)
            {
                if (_rounds.IsRoundOpen)
                {
                    _rounds.NotifyPlaybackFailed(_roundSerialAtStart);
                }

                _errorReason = !string.IsNullOrEmpty(runner.LastError) ? runner.LastError : "Act 修改后重建预览会话失败。";
                _lastActionMessage = _errorReason;
                RaiseChanged();
                return;
            }

            if (runner.State == ActRunnerState.Playing)
            {
                if (clamped > 0f)
                {
                    if (!runner.Seek(clamped, false))
                    {
                        AdoptRuntimeFailure();
                        return;
                    }

                    _time = runner.CurrentTime;
                    _evaluationStarted = true;
                }

                if (wasPaused)
                {
                    runner.Pause();
                    _time = runner.CurrentTime;
                }
                else
                {
                    _time = runner.CurrentTime;
                }
            }
            else if (runner.State == ActRunnerState.Preparing)
            {
                SetPendingApply(clamped, 0f, true, false, !wasPaused);
            }
            else
            {
                _time = runner.CurrentTime;
            }

            RaiseChanged();
        }

        private void StopRoundBecauseBlocked()
        {
            var decision = _rounds.Stop();
            if (decision.IsAccepted)
            {
                Execute(decision);
            }

            _time = 0f;
            _evaluationStarted = false;
            _hasPendingApply = false;
            _errorReason = null;
            _lastActionMessage = null;
            ClearEventLogInternal();
            ValidateCurrent();
            RaiseChanged();
        }

        // ------------------------------------------------------------------ 单一命令执行器

        /// <summary>
        /// 按序执行轮次模型的副作用命令；只有 Accepted 决策才会进入。所有入口都只通过这里落副作用，
        /// 后续 08/09 的结束入口与边界修正也复用同一执行器。
        /// </summary>
        private void Execute(ActPreviewRoundDecision decision)
        {
            if (decision == null || !decision.IsAccepted)
            {
                return;
            }

            var commands = decision.Commands;
            for (var i = 0; i < commands.Count; i++)
            {
                switch (commands[i])
                {
                    case ActPreviewRoundCommand.CaptureBaseline:
                        CaptureBaseline();
                        break;
                    case ActPreviewRoundCommand.StartRound:
                        StartRound(decision.After.RoundSerial);
                        break;
                    case ActPreviewRoundCommand.KeepRound:
                        break;
                    case ActPreviewRoundCommand.EndRound:
                        EndRound();
                        break;
                    case ActPreviewRoundCommand.CleanupTemporaryFacilities:
                        CleanupTemporaryFacilities();
                        break;
                    case ActPreviewRoundCommand.RestoreBaseline:
                        RestoreBaseline();
                        break;
                    case ActPreviewRoundCommand.ResetTimeToZero:
                        ResetTimeToZero();
                        break;
                    case ActPreviewRoundCommand.ClearTarget:
                        ClearTargetReference();
                        break;
                    case ActPreviewRoundCommand.KeepTarget:
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(decision), "未知的预览轮次命令：" + commands[i]);
                }
            }

            // 模型故意不发 RestoreBaseline 的路径（退出 Play、Play 域内切走/关窗/改路径）：只丢弃基线，不做快照还原，
            // 由 Unity 退出 Play 自行回滚场景；清理命令已尽量恢复活实例，这里清掉不再适用的接管记录。
            if (decision.HasCommand(ActPreviewRoundCommand.EndRound) && !decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline))
            {
                _baseline = null;
            }

            if (decision.HasCommand(ActPreviewRoundCommand.CleanupTemporaryFacilities) &&
                !decision.HasCommand(ActPreviewRoundCommand.RestoreBaseline) &&
                !decision.HasCommand(ActPreviewRoundCommand.StartRound))
            {
                ClearTakeoverRecord();
            }
        }

        private void CaptureBaseline()
        {
            var target = _target;
            if (target == null)
            {
                _baseline = null;
                Debug.LogWarning("[ActPreviewController] 取轮初基线时目标为空，本轮无可还原基线。");
                return;
            }

            // 临时 Runner 在 StartRound 才挂载；这里再显式排除一次作为双重保险（已有 Runner 是基线组成部分，不能排除）。
            _baseline = ActPreviewRootSnapshot.Capture(target, exclude: _runner != null && _runnerIsTemporary ? _runner : null);
            MarkSceneDirty(target);
        }

        private void StartRound(int roundSerial)
        {
            _roundSerialAtStart = roundSerial;
            _errorReason = null;
            _lastActionMessage = null;
            _hasPendingApply = false;
            _time = 0f;
            _evaluationStarted = false;
            ClearEventLogInternal();

            var target = _target;
            if (target == null)
            {
                _errorReason = "预览目标已不存在，无法开始本轮。";
                _lastActionMessage = _errorReason;
                return;
            }

            var runner = target.GetComponent<ActRunner>();
            if (runner == null)
            {
                try
                {
                    runner = target.AddComponent<ActRunner>();
                }
                catch (Exception exception)
                {
                    _errorReason = "无法在预览目标上挂载 ActRunner：" + exception.Message;
                    _lastActionMessage = _errorReason;
                    Debug.LogWarning("[ActPreviewController] " + _errorReason);
                    return;
                }

                if (runner == null)
                {
                    _errorReason = "无法在预览目标上挂载 ActRunner。";
                    _lastActionMessage = _errorReason;
                    return;
                }

                // 临时附件：不显示在 Inspector、不保存进场景文件、不进 Build；停止/清理时 DestroyImmediate 移除。
                runner.hideFlags = HideFlags.HideInInspector | HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild;
                _runnerIsTemporary = true;
                _runnerTakenOver = false;
            }
            else
            {
                _runnerIsTemporary = false;
                _runnerTakeover = CaptureTakeover(runner);
                _runnerTakenOver = true;
                // 无条件停掉它可能存在的原播放会话（Idle 时 Stop 幂等、不派发 StateChanged；已完成态会归零时间/清空残留会话）。
                // 停原会话时临时屏蔽预览回调，避免把这次同步 StateChanged(Idle) 当成预览状态变化。
                _ignoreRunnerCallbacks = true;
                try
                {
                    runner.Stop();
                }
                finally
                {
                    _ignoreRunnerCallbacks = false;
                }
            }

            _runner = runner;
            SubscribeRunner(runner);
            if (_rounds.Domain == ActPreviewDomain.Play)
            {
                // Play 域：真实 Unity 生命周期驱动（AutoUpdate=true，真实 Time.deltaTime/FixedUpdate，PlayModeOnly 节点真实执行）。
                // 已有 ActRunner 若原本 enabled=false，临时启用让 Update/FixedUpdate 真正运行；结束接管时 RestoreTakeover 还原原值。
                runner.AutoUpdate = true;
                runner.EditModePreviewGate = false;
                runner.IgnoreTimeScale = false;
                if (!_runnerIsTemporary && !runner.enabled)
                {
                    runner.enabled = true;
                }
            }
            else
            {
                runner.AutoUpdate = false;
                runner.EditModePreviewGate = true;
                runner.IgnoreTimeScale = true;
            }

            runner.Loop = _loop;
            runner.Speed = _speed;
            // 只有预览临时挂载的 Runner 才由控制器配置 loader；已有 Runner 的 loader 配置（注入/工厂/自有）没有公开的
            // 无损读取口，接管时不覆盖它，也不在结束时 Dispose（Stop 归还自有 loader 是 ActRunner 原有语义）。
            if (_runnerIsTemporary)
            {
                if (_injectedLoader != null)
                {
                    runner.SetAssetLoader(_injectedLoader);
                }
                else
                {
                    runner.SetLoaderFactory(ActPreviewDefaultLoader.Spawn, ActPreviewDefaultLoader.Release);
                }
            }

            MarkSceneDirty(target);

            // 本轮的序号已在调用前记录：空 Act / 准备失败可能在 Play 内同步触发 Completed/Failed 回调。
            runner.Play(_asset);
            AdoptRunnerProblems();
            if (runner.State != ActRunnerState.Error)
            {
                _time = runner.CurrentTime;
            }
        }

        private void EndRound()
        {
            var runner = _runner;
            if (runner == null)
            {
                return;
            }

            _ignoreRunnerCallbacks = true;
            try
            {
                // 无条件的幂等停止：自然播完后 Runner.State 已是 Idle 但 CurrentTime 仍停在 Duration，
                // 也必须停掉预览会话（不派发事件）并把时间归 0。
                runner.Stop();
            }
            finally
            {
                _ignoreRunnerCallbacks = false;
            }

            _hasPendingApply = false;
        }

        private void CleanupTemporaryFacilities()
        {
            _hasPendingApply = false;
            var runner = _runner;
            _runner = null;
            if (runner != null)
            {
                UnsubscribeRunner(runner);
                _ignoreRunnerCallbacks = true;
                try
                {
                    runner.Stop();
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[ActPreviewController] 停止 Runner 会话时发生异常：" + exception.Message);
                }
                finally
                {
                    _ignoreRunnerCallbacks = false;
                }

                if (_runnerIsTemporary)
                {
                    // 临时附件：直接从场景对象移除（不经过 Undo.AddComponent/RecordObject，不产生 Undo 条目）。
                    // EditMode 立即销毁；Play 域用 Unity 标准的帧末 Destroy（不销毁正在运行场景对象的立即销毁风险），
                    // 并在退出 Play 时由 Unity 自身回滚/销毁；RestoreBaseline 的兜底清理也会处理仍挂着的临时组件。
                    try
                    {
                        if (Application.isPlaying)
                        {
                            UnityEngine.Object.Destroy(runner);
                        }
                        else
                        {
                            UnityEngine.Object.DestroyImmediate(runner);
                        }
                    }
                    catch (Exception exception)
                    {
                        Debug.LogWarning("[ActPreviewController] 移除临时 ActRunner 失败：" + exception.Message);
                    }
                }
                else if (_runnerTakenOver)
                {
                    RestoreTakeover(runner, _runnerTakeover);
                }
            }

            _runnerIsTemporary = false;
            // 已有 Runner 的接管记录保留到本决策末尾：若轮中用户删掉了原 Runner，根快照会在 RestoreBaseline 重建新实例，
            // 由 ReapplyTakeoverAfterRestore 补写接管前设置；没有 RestoreBaseline 的路径在 Execute 收尾清掉记录。
        }

        private void ClearTakeoverRecord()
        {
            _runnerTakenOver = false;
            _runnerTakeover = default(RunnerTakeover);
        }

        /// <summary>
        /// 根快照还原之后补写一次接管设置：同实例时是幂等复写（Cleanup 已恢复过）；原 Runner 被用户删掉并由快照重建时，
        /// 把快照无法保存的接管前设置（如 EditModePreviewGate 自动属性）与启用/循环/速度等写回活实例。
        /// </summary>
        private void ReapplyTakeoverAfterRestore()
        {
            if (!_runnerTakenOver)
            {
                return;
            }

            var takeover = _runnerTakeover;
            ClearTakeoverRecord();
            var target = _target;
            if (target == null)
            {
                return;
            }

            ActRunner live;
            try
            {
                live = target.GetComponent<ActRunner>();
            }
            catch (Exception)
            {
                live = null;
            }

            if (live != null)
            {
                RestoreTakeover(live, takeover);
            }
        }

        private static RunnerTakeover CaptureTakeover(ActRunner runner)
        {
            return new RunnerTakeover
            {
                Loop = runner.Loop,
                Speed = runner.Speed,
                Enabled = runner.enabled,
                AutoUpdate = runner.AutoUpdate,
                IgnoreTimeScale = runner.IgnoreTimeScale,
                EditModePreviewGate = runner.EditModePreviewGate
            };
        }

        private void RestoreTakeover(ActRunner runner, RunnerTakeover takeover)
        {
            if (runner == null)
            {
                return;
            }

            try
            {
                runner.Stop();

                runner.Loop = takeover.Loop;
                runner.Speed = takeover.Speed;
                runner.AutoUpdate = takeover.AutoUpdate;
                runner.IgnoreTimeScale = takeover.IgnoreTimeScale;
                runner.EditModePreviewGate = takeover.EditModePreviewGate;
                runner.enabled = takeover.Enabled;
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ActPreviewController] 恢复已有 ActRunner 的接管前设置时发生异常：" + exception.Message);
            }
        }

        private void RestoreBaseline()
        {
            var snapshot = _baseline;
            _baseline = null;
            if (snapshot != null)
            {
                if (!snapshot.IsTargetAlive)
                {
                    // 目标在轮中已被销毁：无法还原，安全丢弃基线（不抛异常、不打断窗口）。
                }
                else
                {
                    snapshot.Restore();
                }
            }

            // 根快照可能重建了轮中被用户删掉的已有 ActRunner 实例：把接管前设置补写回活实例。
            ReapplyTakeoverAfterRestore();
        }

        /// <summary>
        /// 无条件幂等兜底清理：撤销预览订阅、停会话、移除临时 Runner / 撤销已有 Runner 接管并补写重建实例，
        /// 再对仍保留的基线做一次还原。供 Dispose / 关窗 / 异常路径重复调用。
        /// </summary>
        private void ReleasePreviewFacilities()
        {
            _hasPendingApply = false;
            if (_runner != null || _runnerIsTemporary || _runnerTakenOver)
            {
                CleanupTemporaryFacilities();
            }

            if (_baseline != null)
            {
                RestoreBaseline();
            }

            ClearTakeoverRecord();
            _runner = null;
            _runnerIsTemporary = false;
        }

        private void ResetTimeToZero()
        {
            _time = 0f;
            _evaluationStarted = false;
            _hasPendingApply = false;
        }

        private void ClearTargetReference()
        {
            _target = null;
        }

        private static readonly List<EventBoundary> BoundaryBuffer = new List<EventBoundary>();

        private void MarkSceneDirty(GameObject target)
        {
            if (target == null)
            {
                return;
            }

            // Play 域没有编辑器 Undo/标脏语义：不对运行时副本调用 MarkSceneDirty（退出由 Unity 自行回滚场景）。
            if (Application.isPlaying)
            {
                return;
            }

            var scene = target.scene;
            if (scene.IsValid() && scene.isLoaded)
            {
                EditorSceneManager.MarkSceneDirty(scene);
            }
        }

        // ------------------------------------------------------------------ Runner 会话辅助

        private bool ResumeRunnerSession()
        {
            var runner = _runner;
            if (runner == null)
            {
                return false;
            }

            if (_hasPendingApply)
            {
                // 仍在异步准备：准备完成后 Seek 到目标时间再继续播放。
                _pendingApplyResume = true;
                return true;
            }

            switch (runner.State)
            {
                case ActRunnerState.Playing:
                    return true;
                case ActRunnerState.Paused:
                    runner.Resume();
                    _time = runner.CurrentTime;
                    return runner.State == ActRunnerState.Playing;
                case ActRunnerState.Preparing:
                    return true;
                default:
                    // 本轮阶段为 Paused 但 Runner 会话已不在（异常恢复）：在同一轮/原基线上按当前时间重启会话。
                    return StartRunnerAtCurrentTime(_time, true);
            }
        }

        private bool RestartRunnerSessionFromZero()
        {
            var runner = _runner;
            if (runner == null)
            {
                return false;
            }

            if (runner.State != ActRunnerState.Idle)
            {
                runner.Stop();
            }

            var played = runner.Play(_asset);
            AdoptRunnerProblems();
            if (!played || runner.State == ActRunnerState.Error)
            {
                AdoptRuntimeFailure();
                return false;
            }

            _time = runner.CurrentTime;
            return true;
        }

        private bool StartRunnerAtCurrentTime(float time, bool play)
        {
            var runner = _runner;
            if (runner == null)
            {
                return false;
            }

            if (runner.State != ActRunnerState.Idle)
            {
                runner.Stop();
            }

            var played = runner.Play(_asset);
            AdoptRunnerProblems();
            if (!played || runner.State == ActRunnerState.Error)
            {
                AdoptRuntimeFailure();
                return false;
            }

            var clamped = Mathf.Clamp(time, 0f, Mathf.Max(0f, Duration));
            if (runner.State == ActRunnerState.Playing)
            {
                if (!play)
                {
                    runner.Pause();
                }

                if (clamped > 0f)
                {
                    if (!runner.Seek(clamped, false))
                    {
                        AdoptRuntimeFailure();
                        return false;
                    }
                }

                _time = runner.CurrentTime;
                _evaluationStarted = clamped > 0f || _evaluationStarted;
            }
            else if (runner.State == ActRunnerState.Preparing)
            {
                SetPendingApply(clamped, 0f, true, false, play);
            }

            return true;
        }

        private void SetPendingApply(float time, float from, bool includeAtFrom, bool logCrossings, bool resume)
        {
            _hasPendingApply = true;
            _pendingApplyTime = time;
            _pendingApplyFrom = from;
            _pendingApplyIncludeAtFrom = includeAtFrom;
            _pendingApplyLogCrossings = logCrossings;
            _pendingApplyResume = resume;
        }

        private void ApplyPendingApply()
        {
            if (!_hasPendingApply)
            {
                return;
            }

            var runner = _runner;
            if (runner == null || runner.State == ActRunnerState.Error)
            {
                _hasPendingApply = false;
                return;
            }

            if (runner.State != ActRunnerState.Playing && runner.State != ActRunnerState.Paused)
            {
                return;
            }

            var time = _pendingApplyTime;
            var from = _pendingApplyFrom;
            var includeAtFrom = _pendingApplyIncludeAtFrom;
            var logCrossings = _pendingApplyLogCrossings;
            var resume = _pendingApplyResume;
            _hasPendingApply = false;

            var needsSeek = time > 0f || from > 0f || logCrossings;
            if (needsSeek)
            {
                if (!runner.Seek(time, false))
                {
                    AdoptRuntimeFailure();
                    return;
                }

                _time = runner.CurrentTime;
                _evaluationStarted = true;
                if (logCrossings)
                {
                    LogScrubCrossings(from, _time, includeAtFrom, false);
                }
            }
            else
            {
                _time = 0f;
            }

            if (resume)
            {
                if (runner.State == ActRunnerState.Paused)
                {
                    runner.Resume();
                }
            }
            else if (runner.State == ActRunnerState.Playing)
            {
                runner.Pause();
            }

            AdoptRunnerProblems();
            RaiseChanged();
        }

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

        private void UnsubscribeRunner(ActRunner runner)
        {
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

        private void HandleRunnerStarted(ActRunner runner)
        {
            if (_disposed || _ignoreRunnerCallbacks || !ReferenceEquals(runner, _runner))
            {
                return;
            }

            AdoptRunnerProblems();
            if (_hasPendingApply && runner.State == ActRunnerState.Playing)
            {
                ApplyPendingApply();
                return;
            }

            _time = runner.CurrentTime;
            RaiseChanged();
        }

        private void HandleRunnerCompleted(ActRunner runner)
        {
            if (_disposed || _ignoreRunnerCallbacks || !ReferenceEquals(runner, _runner))
            {
                return;
            }

            AdoptRunnerProblems();
            _time = runner.CurrentTime;
            _rounds.NotifyPlaybackCompleted(_roundSerialAtStart);
            RaiseChanged();
        }

        private void HandleRunnerStateChanged(ActRunner runner)
        {
            if (_disposed || _ignoreRunnerCallbacks || !ReferenceEquals(runner, _runner))
            {
                return;
            }

            switch (runner.State)
            {
                case ActRunnerState.Preparing:
                    AdoptRunnerProblems();
                    _time = 0f;
                    RaiseChanged();
                    break;
                case ActRunnerState.Playing:
                    AdoptRunnerProblems();
                    if (_hasPendingApply)
                    {
                        ApplyPendingApply();
                        return;
                    }

                    _time = runner.CurrentTime;
                    RaiseChanged();
                    break;
                case ActRunnerState.Paused:
                    _time = runner.CurrentTime;
                    RaiseChanged();
                    break;
                case ActRunnerState.Error:
                    AdoptRuntimeFailure();
                    break;
                default:
                    // Idle：自然播完由 Completed 处理；Stop/清理的同步 StateChanged 不应改轮次状态。
                    break;
            }
        }

        private void HandleRunnerFailed(ActRunner runner)
        {
            if (_disposed || _ignoreRunnerCallbacks || !ReferenceEquals(runner, _runner))
            {
                return;
            }

            AdoptRuntimeFailure();
        }

        private void HandleRunnerEventRaised(ActEventContext context)
        {
            if (_disposed || _ignoreRunnerCallbacks)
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
            _lastActionMessage = message;
            _time = runner != null ? runner.CurrentTime : _time;
            _hasPendingApply = false;
            if (_rounds.IsRoundOpen)
            {
                _rounds.NotifyPlaybackFailed(_roundSerialAtStart);
            }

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

        private void RaiseChanged()
        {
            var handler = Changed;
            if (handler != null)
            {
                handler();
            }
        }

        private static string ActToken(ActAsset asset)
        {
            return asset == null ? null : asset.GetInstanceID().ToString(CultureInfo.InvariantCulture);
        }

        private static string TargetToken(GameObject target)
        {
            return target == null ? null : target.GetInstanceID().ToString(CultureInfo.InvariantCulture);
        }
    }
}
