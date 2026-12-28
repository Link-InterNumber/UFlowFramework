using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// <see cref="ActRunner"/> 的播放状态。State machine of the <see cref="ActRunner"/> playback host.
    /// </summary>
    public enum ActRunnerState
    {
        /// <summary>空闲：未播放、已停止或自然播完（<see cref="ActRunner.CurrentTime"/> 在自然播完时停在时长，Stop 后归零）。Idle.</summary>
        Idle = 0,

        /// <summary>正在等待节点异步资源准备（全部就绪后才进入 Playing；失败进入 Error）。Waiting for async preparation.</summary>
        Preparing = 1,

        /// <summary>正在播放：手动 Tick 或自动 Update 推进时间；FixedUpdate 执行物理步。Playing.</summary>
        Playing = 2,

        /// <summary>已暂停：时间与物理步都不推进，Resume 后从原时刻续播。Paused.</summary>
        Paused = 3,

        /// <summary>
        /// 错误：仅结构/全局（Act 范围）Error 使 Play 失败或运行期通道异常；不进入 Playing，详情见 Problems / LastError，
        /// Stop 可回到 Idle。节点局部 Error/异常只禁用该节点，其余节点照常 Playing（不进入 Error）。
        /// Error: only Act-scope structural/global failures set this state; node-local faults just skip that node.
        /// </summary>
        Error = 4
    }

    /// <summary>
    /// 挂在目标 GameObject 上的 Act 播放宿主，也是运行时唯一入口（<c>[DisallowMultipleComponent]</c>）。
    /// 它只负责时间源、状态机、事件订阅与加载器归属；求值调度交给纯 C# 的 <see cref="ActPlayback"/> 内核。
    /// Act playback host and sole runtime entry point; owns the time source, state machine, event dispatch and
    /// loader ownership while delegating evaluation to the pure-C# <see cref="ActPlayback"/> kernel.
    /// </summary>
    /// <remarks>
    /// <para><b>状态：</b><see cref="Idle"/> → Play → <see cref="Preparing"/>（有异步准备时）→ <see cref="Playing"/> ⇄
    /// <see cref="Paused"/> → 自然播完回 <see cref="Idle"/>（<see cref="Completed"/>）；只有结构/全局（Act 范围）校验/准备失败
    /// 或通道运行期异常才进 <see cref="Error"/>（<see cref="Failed"/>）。节点局部 Error/异常只禁用并跳过该节点，其余节点
    /// 照常 Playing，<see cref="Problems"/> 记带定位的 Node 范围 Error，<see cref="LastError"/> 保持不变。
    /// Stop 可从任意状态回到 Idle 并把 <see cref="CurrentTime"/> 归零；Pause / Resume / Stop 重复调用幂等。</para>
    /// <para><b>时间：</b>自动更新（<see cref="AutoUpdate"/> 默认 true）在 <c>Update</c> 中用
    /// <see cref="IgnoreTimeScale"/> 选择 <c>Time.deltaTime</c> 或 <c>Time.unscaledDeltaTime</c>，再乘 <see cref="Speed"/>
    /// 调 <c>Tick</c>；宿主/测试可关闭自动更新后手动 <see cref="Tick"/>（不依赖 Unity Update 顺序）。
    /// <see cref="Speed"/> 只缩放播放时间步长，不改变节点区间与时长伸缩率。Loop=true 时到 Duration
    /// 立即回绕到 0 开始下一轮（每轮重发进入/退出，Keep 不跨轮）。Duration&lt;=0 的空 Act 在 Play 内同步完成。</para>
    /// <para><b>事件：</b>事件键节点派发时，先按 key 调用 <see cref="Subscribe"/> 的强类型回调（快照语义：
    /// 派发期间新增/退订只影响之后的派发），再调用 <see cref="EventRaised"/>。key 回调内的异常被隔离（记录日志）
    /// 且不影响其它订阅者与播放；生命周期 <c>Started/Completed/Failed/StateChanged</c> 为普通 C# event。</para>
    /// <para><b>加载器：</b>Play 时若有 <see cref="SetAssetLoader"/> 注入的加载器则借用（不归还，由调用方持有）；
    /// 否则用 <c>AssetUtils.SpawnLoader</c> 自行创建并在播完/Stop/销毁时 <c>AssetUtils.DeSpawnLoader</c> 归还一次。
    /// 所有节点在 Prepare 阶段通过同一加载器发起资源准备；全部就绪才开始计时。</para>
    /// </remarks>
    [DisallowMultipleComponent]
    [System.CLSCompliant(false)]
    public sealed class ActRunner : MonoBehaviour
    {
        [SerializeField] private bool _loop;
        [SerializeField] private float _speed = 1f;
        [SerializeField] private bool _ignoreTimeScale;
        [SerializeField] private bool _autoUpdate = true;

        private readonly List<ActProblem> _problems = new List<ActProblem>();
        private readonly Dictionary<string, Action<ActEventContext>[]> _keyHandlers =
            new Dictionary<string, Action<ActEventContext>[]>(StringComparer.Ordinal);

        private Action<ActEventContext>[] _eventRaisedHandlers = Array.Empty<Action<ActEventContext>>();
        private IAssetLoader _injectedLoader;
        private IAssetLoader _ownedLoader;
        private Func<IAssetLoader> _loaderFactory;
        private Action<IAssetLoader> _loaderReleaser;
        private ActPlayback _playback;
        private ActRunnerState _state = ActRunnerState.Idle;
        private float _currentTime;
        private float _duration;

        // ------------------------------------------------------------------ 配置与状态

        /// <summary>是否循环播放；到 Duration 后回到 0 开始新一轮（每轮重发进入/退出事件，不保留上轮 Keep）。</summary>
        public bool Loop
        {
            get => _loop;
            set => _loop = value;
        }

        /// <summary>播放速度倍率（≥ 0，默认 1）；只缩放时间步长，不改变节点区间长度与拉伸率。非法值（负/NaN/无穷）按 0 处理。</summary>
        public float Speed
        {
            get => _speed;
            set => _speed = !float.IsNaN(value) && !float.IsInfinity(value) && value > 0f ? value : 0f;
        }

        /// <summary>自动更新时是否使用 <c>Time.unscaledDeltaTime</c>（true）而不是 <c>Time.deltaTime</c>（false，默认）。</summary>
        public bool IgnoreTimeScale
        {
            get => _ignoreTimeScale;
            set => _ignoreTimeScale = value;
        }

        /// <summary>是否自动在 <c>Update</c> 推进并在 <c>FixedUpdate</c> 做物理步（默认 true）；关闭后由宿主手动 Tick/PhysicsStep。</summary>
        public bool AutoUpdate
        {
            get => _autoUpdate;
            set => _autoUpdate = value;
        }

        /// <summary>
        /// 「仅 EditMode 确定性预览」门控（默认 false）：为 true 时本次会话按编辑期预览语义编译——仅 Play 模式执行的节点
        /// （音效、特效 Prefab、3D/2D 受力）只参与校验，不加载资源、不实例化/播放/施力；动画、Transform、数值、事件照常真实求值。
        /// 编辑器预览控制器在 EditMode 下开启它；真实运行时与 Play 模式预览保持 false（默认），语义不变。
        /// EditMode deterministic preview gate: Play-mode-only nodes validate but never load/execute; other nodes run normally.
        /// </summary>
        public bool EditModePreviewGate { get; set; }

        /// <summary>当前状态。Current state of the runner.</summary>
        public ActRunnerState State => _state;

        /// <summary>当前时间（秒）：会话存活时为内核时刻，自然播完后停在 Duration，Stop 后为 0。</summary>
        public float CurrentTime => _playback != null ? _playback.Time : _currentTime;

        /// <summary>当前/最近一次会话的总时长（秒）；Error 时保留已编译时长以便定位，Stop 后为 0。</summary>
        public float Duration => _playback != null ? _playback.Duration : _duration;

        /// <summary>
        /// 最近一次 Play 的校验/编译/准备/运行期问题（含 Warning）；Stop 后清空。会话存活期间直接读取内核的实时问题列表
        /// （这样 Preparing 中刚被禁用的节点错误、Playing 中运行期被禁用节点的 Error 立即可见），会话结束后读已采纳的副本。
        /// Problems of the current/last play; live while a session is alive, adopted copy afterwards.
        /// </summary>
        public IReadOnlyList<ActProblem> Problems => _playback != null ? _playback.Problems : _problems;

        /// <summary>最近一次失败的可读原因（含首个 Error 的轨道/节点定位与数量）；成功后清空。Human-readable last failure reason.</summary>
        public string LastError { get; private set; }

        /// <summary>当前会话借用的资源加载器：注入的优先，否则为 Runner 自己创建的那个；尚未 Play 且未注入时为 null。</summary>
        public IAssetLoader AssetLoader => _injectedLoader != null ? _injectedLoader : _ownedLoader;

        // ------------------------------------------------------------------ 生命周期事件

        /// <summary>开始播放（状态变为 Playing 后触发；空 Act 也会先触发再立即 Completed）。Playback started.</summary>
        public event Action<ActRunner> Started;

        /// <summary>自然播完（到达 Duration，状态回到 Idle；Stop 不触发）。Playback completed naturally.</summary>
        public event Action<ActRunner> Completed;

        /// <summary>状态发生变化（State 已更新为新值后触发）。State changed.</summary>
        public event Action<ActRunner> StateChanged;

        /// <summary>Play 校验/准备失败或运行期异常（状态已变为 Error 后触发，详情见 Problems / LastError）。Playback failed.</summary>
        public event Action<ActRunner> Failed;

        /// <summary>
        /// 所有事件键派发（无论 key 是否有人按 key 订阅）都会在此回调；供预览日志/调试观察。同样为快照语义且隔离异常。
        /// Fires for every dispatched event-key event, after key-specific subscribers; useful for preview logs.
        /// </summary>
        public event Action<ActEventContext> EventRaised
        {
            add
            {
                if (value != null)
                {
                    _eventRaisedHandlers = AddHandler(_eventRaisedHandlers, value);
                }
            }
            remove
            {
                if (value != null)
                {
                    _eventRaisedHandlers = RemoveHandler(_eventRaisedHandlers, value);
                }
            }
        }

        // ------------------------------------------------------------------ Unity 生命周期

        private void Update()
        {
            if (!_autoUpdate || _state != ActRunnerState.Playing || _playback == null)
            {
                return;
            }

            Tick(_ignoreTimeScale ? Time.unscaledDeltaTime : Time.deltaTime);
        }

        private void FixedUpdate()
        {
            if (!_autoUpdate || _state != ActRunnerState.Playing || _playback == null)
            {
                return;
            }

            PhysicsStep(Time.fixedDeltaTime);
        }

        private void OnDestroy()
        {
            Dispose();
        }

        /// <summary>
        /// 销毁时的最终清理路径（<c>OnDestroy</c> 调用它；EditMode 测试也可直接调用，二者等价且幂等）：
        /// 静默退出活动节点并释放会话/节点运行时/通道、归还 Runner 自有的加载器、清空问题、时间与全部事件订阅。
        /// 与 <see cref="Stop"/> 不同：Stop 保留订阅且可继续 Play；Dispose 清空订阅，之后的 Play 需要重新 Subscribe。
        /// </summary>
        public void Dispose()
        {
            var playback = _playback;
            _playback = null;
            if (playback != null)
            {
                playback.EventCallback = null;
                playback.Dispose();
            }

            ReleaseOwnedLoader();
            _problems.Clear();
            LastError = null;
            _currentTime = 0f;
            _duration = 0f;
            _state = ActRunnerState.Idle;
            _keyHandlers.Clear();
            _eventRaisedHandlers = Array.Empty<Action<ActEventContext>>();
            _injectedLoader = null;
            _loaderFactory = null;
            _loaderReleaser = null;
        }

        // ------------------------------------------------------------------ 加载器注入

        /// <summary>
        /// 注入替代加载器（测试 fake 或宿主自定义池）；传 null 清除。注入的加载器归调用方所有：Runner 借用它，
        /// 不会在 Stop/销毁时归还；仅对之后开始的 Play 生效。为 null 时 Runner 自行用 <c>AssetUtils.SpawnLoader</c> 创建并归还。
        /// 优先级高于 <see cref="SetLoaderFactory"/>。
        /// </summary>
        public void SetAssetLoader(IAssetLoader loader)
        {
            _injectedLoader = loader;
        }

        /// <summary>
        /// 测试/宿主接缝：替换 Runner 自有加载器的创建与归还入口（成对使用；都传 null 恢复默认的
        /// <c>AssetUtils.SpawnLoader</c> / <c>AssetUtils.DeSpawnLoader</c>）。当未注入固定加载器时，Runner 在 Play 时调用
        /// <paramref name="create"/>，并在自然播完 / Stop / 重播清理 / OnDestroy 时对该实例恰好调用一次
        /// <paramref name="release"/>；用于验证归还次数与异步取消后不泄漏，不改变注入加载器归调用方所有的语义。
        /// </summary>
        public void SetLoaderFactory(Func<IAssetLoader> create, Action<IAssetLoader> release)
        {
            if (create == null || release == null)
            {
                _loaderFactory = null;
                _loaderReleaser = null;
                return;
            }

            _loaderFactory = create;
            _loaderReleaser = release;
        }

        private IAssetLoader ResolveLoader()
        {
            if (_injectedLoader != null)
            {
                return _injectedLoader;
            }

            if (_ownedLoader == null)
            {
                _ownedLoader = _loaderFactory != null
                    ? _loaderFactory()
                    : AssetUtils.SpawnLoader(nameof(ActRunner));
                if (_ownedLoader == null)
                {
                    throw new InvalidOperationException("加载器工厂返回了 null。");
                }
            }

            return _ownedLoader;
        }

        private void ReleaseOwnedLoader()
        {
            var loader = _ownedLoader;
            if (loader == null)
            {
                return;
            }

            _ownedLoader = null;
            if (_loaderReleaser != null)
            {
                _loaderReleaser(loader);
            }
            else
            {
                AssetUtils.DeSpawnLoader(loader);
            }
        }

        // ------------------------------------------------------------------ 播放控制

        /// <summary>
        /// 开始播放一份 Act：先清理旧会话（活动节点退出并释放、归还自有加载器），再校验并编译、创建会话、
        /// 启动节点 Prepare。仅结构/全局（Act 范围）校验/编译/准备失败返回 false 且 State=Error（不进入 Playing）；
        /// 节点局部错误只禁用该节点，其余节点照常播放（Problems 带 Node 范围 Error）。全部同步就绪则返回 true 时
        /// State=Playing（空 Act 已同步完成回到 Idle）；存在异步准备时返回 true 且 State=Preparing，就绪后自动进入 Playing。
        /// 同一目标同时只有一个会话；不修改资产。对已激活会话再 Play 会先清理旧会话。
        /// </summary>
        public bool Play(ActAsset asset)
        {
            StopSessionInternal();
            _state = ActRunnerState.Idle;
            _currentTime = 0f;
            _duration = 0f;
            LastError = null;

            if (asset == null)
            {
                FailWithoutSession("没有可播放的 Act。");
                return false;
            }

            GameObject target;
            try
            {
                target = gameObject;
            }
            catch (MissingReferenceException)
            {
                FailWithoutSession("没有目标 GameObject（Runner 已销毁）。");
                return false;
            }

            if (target == null)
            {
                FailWithoutSession("没有目标 GameObject。");
                return false;
            }

            IAssetLoader loader;
            try
            {
                loader = ResolveLoader();
            }
            catch (Exception exception)
            {
                FailWithoutSession("无法创建资源加载器：" + exception.Message);
                return false;
            }

            var playback = ActPlayback.Compile(asset, target, this, loader, EditModePreviewGate);
            AdoptProblems(playback);
            // 只有 Act 范围（结构/全局）Error 阻塞整条 Act；节点局部 Error 只禁用该节点，其余照常播放。
            if (playback.HasBlockingErrors)
            {
                playback.Dispose();
                ReleaseOwnedLoader();
                FailWithoutSession(null);
                return false;
            }

            _playback = playback;
            _duration = playback.Duration;
            _currentTime = 0f;
            playback.EventCallback = OnPlaybackEvent;
            var completedSynchronously = playback.Prepare(OnPlaybackPrepared);
            if (_state == ActRunnerState.Error)
            {
                return false;
            }

            if (!completedSynchronously && ReferenceEquals(_playback, playback) && _state == ActRunnerState.Idle)
            {
                _state = ActRunnerState.Preparing;
                StateChanged?.Invoke(this);
            }

            return _state != ActRunnerState.Error;
        }

        private void OnPlaybackPrepared(ActPlayback playback)
        {
            if (!ReferenceEquals(_playback, playback))
            {
                return;
            }

            if (playback.HasBlockingErrors || !playback.IsPrepared)
            {
                AdoptProblems(playback);
                _currentTime = playback.Time;
                _duration = playback.Duration;
                _playback = null;
                playback.EventCallback = null;
                LastError = BuildErrorSummary("播放准备失败");
                playback.Dispose();
                ReleaseOwnedLoader();
                _state = ActRunnerState.Error;
                Failed?.Invoke(this);
                StateChanged?.Invoke(this);
                return;
            }

            // 准备阶段节点可能通过共享校验上下文补充 Warning（如零长度 clip）；成功路径也同步到 Runner.Problems，
            // 与编译期校验问题保持一致（失败路径在上面已同步）。
            AdoptProblems(playback);
            _duration = playback.Duration;
            _state = ActRunnerState.Playing;
            Started?.Invoke(this);
            if (!ReferenceEquals(_playback, playback) || _state != ActRunnerState.Playing)
            {
                return;
            }

            StateChanged?.Invoke(this);
            if (!ReferenceEquals(_playback, playback) || _state != ActRunnerState.Playing)
            {
                return;
            }

            if (playback.Duration <= 0f)
            {
                CompletePlayback();
            }
        }

        private void CompletePlayback()
        {
            var playback = _playback;
            if (playback == null)
            {
                return;
            }

            _currentTime = playback.Duration;
            _duration = playback.Duration;
            _playback = null;
            playback.EventCallback = null;
            playback.Dispose();
            ReleaseOwnedLoader();
            _state = ActRunnerState.Idle;
            Completed?.Invoke(this);
            StateChanged?.Invoke(this);
        }

        /// <summary>
        /// 暂停播放：仅 Playing 时生效，否则幂等忽略。暂停期间时间、手动 Tick 与物理步都不推进；Resume 从原时刻续播。
        /// </summary>
        public void Pause()
        {
            if (_state != ActRunnerState.Playing)
            {
                return;
            }

            _state = ActRunnerState.Paused;
            StateChanged?.Invoke(this);
        }

        /// <summary>恢复暂停：仅 Paused 且会话仍然存活时生效，否则幂等忽略。</summary>
        public void Resume()
        {
            if (_state != ActRunnerState.Paused || _playback == null)
            {
                return;
            }

            _state = ActRunnerState.Playing;
            StateChanged?.Invoke(this);
        }

        /// <summary>
        /// 停止播放：幂等。按当前时刻静默退出活动节点（不派发事件回调；节点 Keep 终态、Restore 由内核/通道结算）、
        /// 释放会话与节点运行时、归还有关加载器、清空问题；CurrentTime 与 Duration 归零、State 回 Idle。
        /// 自然播完后调用会归零并清空状态（不重复触发事件）。
        /// </summary>
        public void Stop()
        {
            var previousState = _state;
            StopSessionInternal();
            _state = ActRunnerState.Idle;
            if (previousState != ActRunnerState.Idle)
            {
                StateChanged?.Invoke(this);
            }
        }

        /// <summary>
        /// 手动推进播放（<see cref="AutoUpdate"/> 关闭时由宿主/测试调用）：仅 Playing 时生效，忽略非 Playing 状态。
        /// 负值或 NaN 视为 0（首帧 Tick(0) 会处理 0 时刻的进入边界）；时间步长乘 <see cref="Speed"/>；
        /// Loop 时自动回绕；跨过 Duration 而非 Loop 时自然完成并触发 <see cref="Completed"/>。
        /// 不依赖 Unity Update 顺序。
        /// </summary>
        public void Tick(float deltaTime)
        {
            if (_state != ActRunnerState.Playing || _playback == null)
            {
                return;
            }

            if (float.IsNaN(deltaTime) || deltaTime < 0f)
            {
                deltaTime = 0f;
            }

            var speed = _speed;
            var remaining = speed > 0f ? deltaTime * speed : 0f;
            if (!(remaining > 0f))
            {
                var idlePlayback = _playback;
                idlePlayback.Advance(0f);
                if (!ReferenceEquals(_playback, idlePlayback))
                {
                    return;
                }

                SyncNodeProblems(idlePlayback);
                CheckRuntimeError();
                return;
            }

            while (remaining > 0f && _state == ActRunnerState.Playing)
            {
                var playback = _playback;
                if (playback == null)
                {
                    return;
                }

                var duration = playback.Duration;
                if (!(duration > 0f))
                {
                    CompletePlayback();
                    return;
                }

                var tolerance = ActPlayback.DurationSnapTolerance * Mathf.Max(1f, duration);
                var toEnd = duration - playback.Time;
                if (toEnd < 0f)
                {
                    toEnd = 0f;
                }

                if (remaining < toEnd)
                {
                    playback.Advance(remaining);
                    if (!ReferenceEquals(_playback, playback))
                    {
                        return;
                    }

                    SyncNodeProblems(playback);
                    if (CheckRuntimeError())
                    {
                        return;
                    }

                    // 内核会把落在末尾容差内的推进吸附到 Duration（与小步累加/大步到末尾对齐）；
                    // 吸附后继续走完成/回绕分支，避免停在 Duration 却仍处于 Playing。
                    if (duration - playback.Time > tolerance)
                    {
                        return;
                    }

                    remaining = 0f;
                }
                else
                {
                    if (toEnd > 0f || playback.Time < duration)
                    {
                        playback.AdvanceToEnd();
                    }

                    if (!ReferenceEquals(_playback, playback))
                    {
                        return;
                    }

                    SyncNodeProblems(playback);
                    if (CheckRuntimeError())
                    {
                        return;
                    }

                    remaining -= toEnd;
                    if (remaining <= tolerance)
                    {
                        remaining = 0f;
                    }
                }

                if (_loop)
                {
                    playback.RewindRound();
                    if (!ReferenceEquals(_playback, playback))
                    {
                        return;
                    }

                    SyncNodeProblems(playback);
                    if (CheckRuntimeError())
                    {
                        return;
                    }

                    if (!(remaining > 0f))
                    {
                        return;
                    }
                }
                else
                {
                    CompletePlayback();
                    return;
                }
            }
        }

        /// <summary>
        /// 静默重建到 <paramref name="time"/>（钳制到 0..Duration）：活动集与节点状态等价于从 0 正向推进到该时刻；
        /// 默认不派发事件键回调、不补发一次性进入冲量；<paramref name="dispatchEvents"/> 为 true 时按时间顺序派发跨越的边界。
        /// 仅 Playing / Paused 且有存活会话时可用；Playing 中 Seek 后继续播放，Paused 中保持暂停。返回是否成功重建。
        /// </summary>
        public bool Seek(float time, bool dispatchEvents = false)
        {
            var playback = _playback;
            if (playback == null || (_state != ActRunnerState.Playing && _state != ActRunnerState.Paused))
            {
                return false;
            }

            if (!playback.Seek(time, dispatchEvents))
            {
                return false;
            }

            if (ReferenceEquals(_playback, playback))
            {
                _currentTime = playback.Time;
                SyncNodeProblems(playback);
                CheckRuntimeError();
            }

            return ReferenceEquals(_playback, playback) && !playback.IsDisposed && !playback.HasRuntimeError;
        }

        /// <summary>
        /// 手动执行一个固定物理步（<see cref="AutoUpdate"/> 关闭或测试用）：仅 Playing 时对活跃节点调用
        /// <see cref="ActNodeRuntime.OnFixedStep"/>。Paused/Preparing/Idle/Error 时忽略（不补发冲量）。返回是否已施加。
        /// </summary>
        public bool PhysicsStep(float fixedDeltaTime)
        {
            if (_state != ActRunnerState.Playing || _playback == null)
            {
                return false;
            }

            var playback = _playback;
            playback.PhysicsStep(fixedDeltaTime);
            if (!ReferenceEquals(_playback, playback))
            {
                return false;
            }

            SyncNodeProblems(playback);
            if (CheckRuntimeError())
            {
                return false;
            }

            return true;
        }

        // ------------------------------------------------------------------ 事件订阅

        /// <summary>
        /// 按事件 key 订阅强类型回调。key 必须非空、handler 必须非 null。派发使用写时复制快照：回调内
        /// 退订/新订阅不会修改正在派发的集合，只影响之后的派发；同一 handler 可重复订阅并按订阅次数调用。
        /// </summary>
        public void Subscribe(string key, Action<ActEventContext> handler)
        {
            if (string.IsNullOrEmpty(key))
            {
                throw new ArgumentException("事件 key 不能为空。", nameof(key));
            }

            if (handler == null)
            {
                throw new ArgumentNullException(nameof(handler));
            }

            if (_keyHandlers.TryGetValue(key, out var current))
            {
                _keyHandlers[key] = AddHandler(current, handler);
            }
            else
            {
                _keyHandlers.Add(key, new[] { handler });
            }
        }

        /// <summary>退订按 key 的回调；key 为空抛 <see cref="ArgumentException"/>，handler 为 null 抛 <see cref="ArgumentNullException"/>；
        /// 未订阅过则无操作。回调派发期间退订只影响之后的派发。</summary>
        public void Unsubscribe(string key, Action<ActEventContext> handler)
        {
            if (string.IsNullOrEmpty(key))
            {
                throw new ArgumentException("事件 key 不能为空。", nameof(key));
            }

            if (handler == null)
            {
                throw new ArgumentNullException(nameof(handler));
            }

            if (!_keyHandlers.TryGetValue(key, out var current))
            {
                return;
            }

            var next = RemoveHandler(current, handler);
            if (next.Length == 0)
            {
                _keyHandlers.Remove(key);
            }
            else
            {
                _keyHandlers[key] = next;
            }
        }

        private void OnPlaybackEvent(in ActEventContext context)
        {
            var key = context.Key;
            if (!string.IsNullOrEmpty(key) && _keyHandlers.TryGetValue(key, out var handlers))
            {
                for (var i = 0; i < handlers.Length; i++)
                {
                    InvokeHandler(handlers[i], context);
                }
            }

            var raised = _eventRaisedHandlers;
            for (var i = 0; i < raised.Length; i++)
            {
                InvokeHandler(raised[i], context);
            }
        }

        private void InvokeHandler(Action<ActEventContext> handler, in ActEventContext context)
        {
            try
            {
                handler(context);
            }
            catch (Exception exception)
            {
                // 隔离订阅者异常：记录日志，不影响其它订阅者与播放。Isolate subscriber faults.
                Debug.LogException(exception, this);
            }
        }

        private static Action<ActEventContext>[] AddHandler(Action<ActEventContext>[] current, Action<ActEventContext> handler)
        {
            var next = new Action<ActEventContext>[current.Length + 1];
            Array.Copy(current, next, current.Length);
            next[current.Length] = handler;
            return next;
        }

        private static Action<ActEventContext>[] RemoveHandler(Action<ActEventContext>[] current,
            Action<ActEventContext> handler)
        {
            var index = Array.IndexOf(current, handler);
            if (index < 0)
            {
                return current;
            }

            if (current.Length == 1)
            {
                return Array.Empty<Action<ActEventContext>>();
            }

            var next = new Action<ActEventContext>[current.Length - 1];
            Array.Copy(current, 0, next, 0, index);
            Array.Copy(current, index + 1, next, index, current.Length - index - 1);
            return next;
        }

        // ------------------------------------------------------------------ 内部：清理 / 错误 / 摘要

        private void StopSessionInternal()
        {
            var playback = _playback;
            _playback = null;
            if (playback != null)
            {
                playback.EventCallback = null;
                playback.Dispose();
            }

            ReleaseOwnedLoader();
            _problems.Clear();
            LastError = null;
            _currentTime = 0f;
            _duration = 0f;
        }

        private void FailWithoutSession(string message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                _problems.Add(new ActProblem(ActProblemSeverity.Error, message));
                LastError = message;
            }
            else
            {
                LastError = BuildErrorSummary("无法播放");
            }

            _state = ActRunnerState.Error;
            Failed?.Invoke(this);
            StateChanged?.Invoke(this);
        }

        private bool CheckRuntimeError()
        {
            var playback = _playback;
            if (playback == null || !playback.HasRuntimeError)
            {
                return false;
            }

            AdoptProblems(playback);
            _currentTime = playback.Time;
            _duration = playback.Duration;
            _playback = null;
            playback.EventCallback = null;
            LastError = BuildErrorSummary("运行时错误");
            playback.Dispose();
            ReleaseOwnedLoader();
            _state = ActRunnerState.Error;
            Failed?.Invoke(this);
            StateChanged?.Invoke(this);
            return true;
        }

        /// <summary>
        /// 会话存活期间 <see cref="Problems"/> 直接返回内核的实时问题列表；这里在数量变化时同步已采纳的副本
        /// （<see cref="_problems"/>），使会话自然结束（<c>_playback</c> 置空）后 Problems 仍保留本轮全部问题。
        /// 节点运行期钩子异常被内核降级为 Node 范围 Error 时 <see cref="LastError"/> 与 State 不变。
        /// 稳态无错误时只读一次 Count，不分配、不破坏 0 B 契约。
        /// </summary>
        private void SyncNodeProblems(ActPlayback playback)
        {
            if (playback == null || playback.Problems.Count == _problems.Count)
            {
                return;
            }

            AdoptProblems(playback);
        }

        private void AdoptProblems(ActPlayback playback)
        {
            _problems.Clear();
            var problems = playback.Problems;
            for (var i = 0; i < problems.Count; i++)
            {
                _problems.Add(problems[i]);
            }
        }

        private string BuildErrorSummary(string prefix)
        {
            var errorCount = 0;
            var first = default(ActProblem);
            var firstBlocking = default(ActProblem);
            var hasBlocking = false;
            for (var i = 0; i < _problems.Count; i++)
            {
                if (!_problems[i].IsError)
                {
                    continue;
                }

                if (errorCount == 0)
                {
                    first = _problems[i];
                }

                if (!hasBlocking && _problems[i].BlocksPlayback)
                {
                    firstBlocking = _problems[i];
                    hasBlocking = true;
                }

                errorCount++;
            }

            if (errorCount == 0)
            {
                return prefix;
            }

            // 阻塞失败时优先摘要 Act 范围（真正导致失败）的那条 Error；仅节点跳过不设置 LastError。
            var chosen = hasBlocking ? firstBlocking : first;
            var builder = new StringBuilder();
            builder.Append(prefix).Append('：');
            if (chosen.TrackIndex >= 0)
            {
                builder.Append("轨道 ").Append(chosen.TrackIndex + 1);
                if (chosen.NodeIndex >= 0)
                {
                    builder.Append(" · 节点 ").Append(chosen.NodeIndex + 1);
                }

                builder.Append('：');
            }

            builder.Append(chosen.Message);
            if (errorCount > 1)
            {
                builder.Append("（共 ").Append(errorCount).Append(" 个 Error）");
            }

            return builder.ToString();
        }
    }
}
