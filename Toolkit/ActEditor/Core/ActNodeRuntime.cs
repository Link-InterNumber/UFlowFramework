using System;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 一次播放/预览会话编译节点时注入的上下文：目标对象、Runner、借用的加载器、问题收集入口
    /// 与时长伸缩换算。节点可在 <see cref="ActNode.CreateRuntime"/> 中保存需要的信息，但不得写入共享资产。
    /// Per-compilation context: target, runner, borrowed loader, problem sink and length-stretch rate.
    /// </summary>
    public sealed class ActNodeCompileContext
    {
        /// <summary>与本次编译共用的校验上下文；通过它报告运行时准备阶段的错误。Validation/problem sink for compilation.</summary>
        public ActNodeValidationContext Validation { get; }

        /// <summary>节点动作作用的目标 GameObject；未选目标时为 null。The target GameObject, or null.</summary>
        public GameObject Target => Validation.Target;

        /// <summary>所属 Runner；编辑期或纯内核测试中可能为 null。Owning runner, possibly null in tests.</summary>
        [System.CLSCompliant(false)]
        public ActRunner Runner { get; }

        /// <summary>本次会话借用的资源加载器；节点应在准备阶段用它加载并随会话释放。Borrowed asset loader; may be null.</summary>
        public IAssetLoader Loader { get; }

        /// <summary>
        /// 本次会话是否为「仅 EditMode 确定性预览」：为 true 时，仅 Play 模式执行的节点（音效、特效 Prefab、3D/2D 受力）
        /// 必须只参与校验、不在 <c>Prepare/OnEnter/OnTick/OnFixedStep</c> 中加载资源或执行运行时（离屏不实例化、不播放、不施力），
        /// 因为真实的 AudioSource/ParticleSystem/Rigidbody 行为只在 Play 模式有意义。动画/Transform/数值/事件不受影响。
        /// 真实运行时与 Play 模式预览下为 false。
        /// Whether this session is an EditMode-only deterministic preview; Play-mode-only nodes must skip loading and execution.
        /// </summary>
        public bool IsEditModePreview => Validation != null && Validation.IsEditModePreview;

        /// <summary>本次编译的节点数据（只读使用，禁止写回）。The node data being compiled; treat as read-only.</summary>
        public ActNode Node => Validation.Node;

        /// <summary>节点所属轨道下标。Track index of the node being compiled.</summary>
        public int TrackIndex => Validation.TrackIndex;

        /// <summary>节点在轨道内的下标。Node index within its track.</summary>
        public int NodeIndex => Validation.NodeIndex;

        /// <summary>节点时长的快捷读取；无节点时为 0。Node length quick access; zero when no node.</summary>
        public float Length => Validation.Node == null ? 0f : Validation.Node.length;

        /// <summary>
        /// 正在编译的会话内核；由 <see cref="ActPlayback.Compile"/> 创建时非 null，手工构造上下文时为 null。
        /// 内置节点（同一 UFlow 程序集）可在 <c>CreateRuntime</c> 中通过它注册会话级通道处理
        /// （<see cref="ActPlayback.AddPass"/>，数值混合等跨节点批处理用）、派发命名事件或读取当前求值状态；
        /// 测试程序集经 <c>InternalsVisibleTo</c> 也可访问。自定义节点作者通常不需要它。
        /// Owning compiled session (internal seam for built-in nodes and tests); null for hand-built contexts.
        /// </summary>
        internal ActPlayback Playback { get; }

        /// <summary>
        /// 本节点在会话规范顺序（轨道升序 → start 升序 → id 序数升序）中的槽位；手工构造上下文时为 -1。
        /// 供内置节点编译通道缓冲时定位自己的规范顺序（内部接缝，测试程序集可访问）。
        /// Canonical slot of the node within the session; -1 outside compilation.
        /// </summary>
        internal int NodeSlot { get; }

        /// <summary>创建编译上下文。<paramref name="runner"/> 与 <paramref name="loader"/> 可为 null。</summary>
        [System.CLSCompliant(false)]
        public ActNodeCompileContext(ActNodeValidationContext validation, ActRunner runner, IAssetLoader loader)
            : this(validation, runner, loader, null, -1)
        {
        }

        internal ActNodeCompileContext(ActNodeValidationContext validation, ActRunner runner, IAssetLoader loader,
            ActPlayback playback, int nodeSlot)
        {
            Validation = validation ?? throw new ArgumentNullException(nameof(validation));
            Runner = runner;
            Loader = loader;
            Playback = playback;
            NodeSlot = nodeSlot;
        }

        /// <summary>
        /// 通过共享校验上下文报告节点局部错误：编译期报该错误只禁用并跳过该节点，其余节点照常预览/播放
        /// （结构/全局错误由内建校验器用 <see cref="ActNodeValidationContext.StructuralError"/> 报告）。
        /// Report a node-local problem; compilation skips this node without blocking the rest of the Act.
        /// </summary>
        public void Error(string message) => Validation.Error(message);

        /// <summary>通过共享校验上下文报告警告。Report a warning through the shared sink.</summary>
        public void Warning(string message) => Validation.Warning(message);

        /// <summary>
        /// 计算把节点时长拉伸后的源播放倍率：<c>speedMultiplier * naturalDuration / node.length</c>。
        /// 节点被拉长时倍率小于 1（变慢），被压短时大于 1（变快）。当自然时长或节点时长非正时返回 0。
        /// Source playback rate after timeline stretching: <c>speedMultiplier * naturalDuration / length</c>.
        /// Returns 0 when either duration is non-positive or non-finite.
        /// </summary>
        /// <param name="naturalDuration">资源自然时长（秒）；无自然时长的时间型节点可传 1。Natural duration in seconds.</param>
        /// <param name="speedMultiplier">节点自身的速度倍率，默认 1。Node speed multiplier, default 1.</param>
        public float GetPlaybackRate(float naturalDuration, float speedMultiplier = 1f)
        {
            return ComputePlaybackRate(naturalDuration, Length, speedMultiplier);
        }

        /// <summary>
        /// 时长拉伸速率公式的纯函数形式（供节点/编辑器面板复用同一契约）：
        /// <c>speedMultiplier * naturalDuration / length</c>；任一参数非正或非有限时返回 0。
        /// Pure stretch-rate formula shared by nodes and the inspector; returns 0 for non-positive/non-finite input.
        /// </summary>
        /// <param name="naturalDuration">资源自然时长（秒）。Natural duration in seconds.</param>
        /// <param name="length">节点当前时长（秒）。Current node length in seconds.</param>
        /// <param name="speedMultiplier">节点速度倍率。Node speed multiplier.</param>
        public static float ComputePlaybackRate(float naturalDuration, float length, float speedMultiplier)
        {
            if (!(naturalDuration > 0f) || float.IsInfinity(naturalDuration) ||
                !(length > 0f) || float.IsInfinity(length) ||
                !(speedMultiplier > 0f) || float.IsInfinity(speedMultiplier))
            {
                return 0f;
            }

            return speedMultiplier * naturalDuration / length;
        }
    }

    /// <summary>
    /// 每次播放/预览会话由 <see cref="ActNode.CreateRuntime"/> 创建的节点运行时状态。
    /// 生命周期：<c>Prepare</c> → <c>OnEnter</c> → <c>OnTick</c>* → <c>OnExit</c> → <c>Dispose</c>。
    /// 只有准备成功完成后内核才会调用进入/逐帧钩子；资源未就绪不得进入。
    /// Per-session state created by <see cref="ActNode.CreateRuntime"/>. Lifecycle:
    /// Prepare → (ready) OnEnter → OnTick* → OnExit → Dispose. The kernel never calls Enter/Tick before
    /// preparation succeeds. Enter/Tick/Exit are the hot path and must not allocate managed memory.
    /// </summary>
    /// <remarks>
    /// 运行时状态只能保存在本对象或目标对象组件中，禁止写回共享 <see cref="ActNode"/>。
    /// 停播、取消、切换或销毁时内核调用 <see cref="OnExit"/>（如已进入）并最终调用 <see cref="Dispose"/>。
    /// </remarks>
    public abstract class ActNodeRuntime : IDisposable
    {
        /// <summary>
        /// 准备阶段：发起异步加载或初始化。就绪后调用一次 <c>complete(true)</c>；失败时先通过
        /// <see cref="ActNodeCompileContext.Error"/> 报告问题，再调用一次 <c>complete(false)</c>。
        /// 默认实现同步完成。<paramref name="complete"/> 可能为 null。不得在准备完成前调用进入/逐帧。
        /// Prepare once; invoke complete(true) when ready, or report through the compile context and invoke
        /// complete(false) on failure. May complete synchronously. Cancellation is signalled by Dispose.
        /// </summary>
        public virtual void Prepare(Action<bool> complete)
        {
            if (complete != null)
            {
                complete(true);
            }
        }

        /// <summary>进入节点区间；<paramref name="localTime"/> 为节点局部时间（秒，0..length）。Enter the interval.</summary>
        public virtual void OnEnter(float localTime) { }

        /// <summary>
        /// 按节点局部时间采样（秒，0..length）；只在活动区间内调用。<paramref name="deltaTime"/> 是本次 tick
        /// 相对该节点上一次 OnTick 推进的局部时间长度：首次以 OnEnter 的局部时间 0 为基准；一次 Advance
        /// 跨越边界时会按各次结算分段（各段之和等于 localTime 的推进量），Seek 重建或循环回绕后从重新进入起计。
        /// 与 localTime 同为已含 Runner.Speed 缩放的局部时间口径，非负；热路径，必须 0 分配。
        /// Sample at local time. <paramref name="deltaTime"/> is the non-negative local-time advance since this
        /// node's previous OnTick (baseline 0 on OnEnter); intermediate boundary settlements get separate segments
        /// that sum to the local-time advance, and Seek/round rebuilds restart from entry. Hot path.
        /// </summary>
        public virtual void OnTick(float localTime, float deltaTime) { }

        /// <summary>离开区间、播完或中途停止时调用；<paramref name="localTime"/> 为退出时局部时间。Leave the interval.</summary>
        public virtual void OnExit(float localTime) { }

        /// <summary>
        /// 固定物理步钩子：仅在节点处于活动区间且 Runner 正在 Playing（未暂停）时，由
        /// <see cref="ActRunner.FixedUpdate"/> 或手动 <see cref="ActPlayback.PhysicsStep"/> 按规范顺序调用。
        /// 供受力等节点在物理步施力；默认空实现。必须无托管分配。物理步与主时间轴解耦：
        /// <paramref name="fixedDeltaTime"/> 是物理步长，不乘 Runner.Speed。
        /// Fixed-step hook for active nodes while playing; used by force nodes. Must not allocate.
        /// </summary>
        public virtual void OnFixedStep(float fixedDeltaTime) { }

        /// <summary>
        /// 循环回绕或 Seek 重建前调用，用于清理按轮次存在的运行时状态（Prepare 只做一次，不重建实例）。
        /// Called before a loop rewind or a Seek rebuild so per-round state can be cleared. No allocation.
        /// </summary>
        public virtual void OnRoundReset() { }

        /// <summary>
        /// 释放本运行时持有的资源并取消未完成的异步工作；幂等，迟到回调必须被忽略。
        /// Release owned resources and cancel pending async work; must be idempotent and ignore late callbacks.
        /// </summary>
        public virtual void Dispose() { }
    }
}
