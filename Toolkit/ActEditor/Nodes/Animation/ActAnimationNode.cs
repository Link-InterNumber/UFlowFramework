using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 「动画 / 动画片段」内置节点：在区间 <c>[start, end)</c> 内用 **Manual** <see cref="PlayableGraph"/> +
    /// <see cref="AnimationPlayableOutput"/> 接管目标 Animator，按节点局部时间手动采样一个
    /// <see cref="AnimationClip"/>；把节点拉长变慢、压短变快（源时间速率 = <c>speedMultiplier × D / length</c>，
    /// 自然时长 D = <c>clip.length</c>）。
    /// Built-in animation clip node driving the target Animator with a manual PlayableGraph; see spec §4/§5.
    /// </summary>
    /// <remarks>
    /// <para><b>资源：</b><see cref="clip"/> 是 <see cref="AssetPath{T}"/>；会话 Prepare 阶段经借用的
    /// <see cref="IAssetLoader"/> 一次发起全部（不同地址的）clip 加载（同一地址共享一次加载），全部就绪后内核才进入
    /// Playing。空路径、speedMultiplier 非法是校验 Error；缺 Animator 在编译期（有目标时）报 Error；加载失败/空资源/
    /// 加载器异常 → 带节点定位与地址的 Error 并进入 Error（不挂起）。已接受的地址在会话结束时经
    /// <see cref="IAssetLoader.Release(string)"/> 恰好归还一次；取消后迟到的成功/失败回调按 generation 忽略。</para>
    /// <para><b>接管：</b>进入区间时记录原 <c>runtimeAnimatorController</c>、<c>enabled</c>、<c>applyRootMotion</c>、
    /// <c>cullingMode</c>，然后清空 controller、禁用 root motion、设 AlwaysAnimate 并启用 Animator，创建手动更新的
    /// PlayableGraph（<c>AnimationClipPlayable → AnimationPlayableOutput(animator)</c>）。进入与每次 <c>OnTick</c> 只做
    /// “算源时间 → SetTime → Evaluate(0)”；不重新建图、不分配托管内存。退出/Stop/自然播完/销毁时销毁图并恢复原状态。</para>
    /// <para><b>时长拉伸：</b>每次求值都读取节点**当前**的 <c>length</c>、<c>speedMultiplier</c>、<c>loop</c>（共享数据只读），
    /// 不在编译期缓存倍率：源时间 = <c>localTime × speedMultiplier × D / length</c>；loop 对 D 取模（含节点末回到 0），
    /// 非 loop 夹在 [0, D]（到 D 停末帧，与 clip 自带 wrapMode 无关）。同一局部时间 t 下 length 加倍 → 源时间减半；
    /// 同一归一化进度 u=t/length 下源时间 = u × speedMultiplier × D（与 length 无关）。<see cref="ActRunner.Speed"/>
    /// 只缩放时间轴推进速度，不改变该映射。修改 length 后无需重建，下一次求值（含 Seek/Tick）即用新速率。</para>
    /// <para><b>区间：</b>半开 <c>[start, end)</c>；退出/Seek 离开区间恢复 Animator（保留最后采样值）；再进入重新接管并新建图。
    /// 同一目标上多个动画节点的活动区间重叠是校验 Error（<see cref="ActValidator"/>，双方定位）；端点相邻允许并按顺序交接。</para>
    /// </remarks>
    [Serializable]
    [System.CLSCompliant(false)]
    [ActNode("动画", "动画片段",
        Description = "用 AssetPath<AnimationClip> 经 UFlow IAssetLoader 异步加载动画片段；进入区间时用 Manual PlayableGraph 接管目标 Animator 按节点时间采样，loop 取模或到 clip 末停末帧；拉长节点变慢、压短变快；退出恢复原 Animator 控制器/启用状态并销毁图。",
        Keywords = "animation, animator, clip, playable, graph, 动画, 片段, 动画片段, 播放, 循环, 拉伸, 变速")]
    public sealed class ActAnimationNode : ActNode
    {
        private const string GraphName = "ActAnimationGraph";
        private const string OutputName = "ActAnimationOutput";
        private const string EmptyPathMessage = "动画片段资源路径为空：请在 clip 中指定 AnimationClip 资产路径";
        private const string MissingAnimatorMessage = "目标缺少 Animator 组件：动画片段节点需要目标上的 Animator";

        // 诊断计数（internal，仅测试与性能基准断言用）：图创建/销毁/活跃数、Evaluate 次数、已接受加载与归还次数。
        internal static long DiagnosticGraphsCreated;
        internal static long DiagnosticGraphsDestroyed;
        internal static long DiagnosticActiveGraphs;
        internal static long DiagnosticEvaluates;
        internal static long DiagnosticLoads;
        internal static long DiagnosticReleases;

        internal static void ResetDiagnostics()
        {
            DiagnosticGraphsCreated = 0;
            DiagnosticGraphsDestroyed = 0;
            DiagnosticActiveGraphs = 0;
            DiagnosticEvaluates = 0;
            DiagnosticLoads = 0;
            DiagnosticReleases = 0;
        }

        /// <summary>动画片段资源路径（<c>AssetPath&lt;AnimationClip&gt;.assetPath</c> 经 UFlow 加载器加载）。Clip asset path.</summary>
        public AssetPath<AnimationClip> clip = new AssetPath<AnimationClip>();

        /// <summary>是否循环播放片段：源时间对 clip.length 取模（节点末回到 0）。忽略 clip 自身的 wrapMode。Whether to loop the clip.</summary>
        public bool loop;

        /// <summary>节点自身的速度倍率，默认 1（须为正的有限数值，否则校验 Error）。Node speed multiplier; default 1.</summary>
        public float speedMultiplier = 1f;

        /// <summary>
        /// 当前有效播放倍率 = <c>speedMultiplier × naturalDuration / length</c>（任一参数非正/非有限时为 0）。
        /// 与 04 的 <see cref="ActNodeCompileContext.GetPlaybackRate"/> 使用同一公式；每次调用读取当前 <c>length</c>，
        /// 不缓存旧倍率。Effective source playback rate using the current node length; zero for invalid input.
        /// </summary>
        /// <param name="naturalDuration">片段自然时长（秒）= <c>clip.length</c>。Natural clip duration in seconds.</param>
        public float GetPlaybackRate(float naturalDuration)
        {
            return ActNodeCompileContext.ComputePlaybackRate(naturalDuration, length, speedMultiplier);
        }

        /// <summary>
        /// 按当前 <c>length</c>/<c>speedMultiplier</c>/<c>loop</c> 计算节点局部时间 <paramref name="localTime"/> 的源 clip 时间：
        /// loop 对 D 取模，非 loop 夹在 [0, D]；D 或 length 非正/非有限时返回 0。每次调用读取当前节点值。
        /// </summary>
        /// <param name="localTime">节点局部时间（秒，0..length）。Node-local time in seconds.</param>
        /// <param name="naturalDuration">片段自然时长 D（秒）。Natural clip duration in seconds.</param>
        public float GetSourceTime(float localTime, float naturalDuration)
        {
            return (float)ComputeSourceTime(localTime, naturalDuration, length, speedMultiplier, loop);
        }

        /// <summary>
        /// 源时间映射的纯函数形式（double 计算）：<c>localTime × speedMultiplier × D / length</c>；loop 取模
        /// （节点末精确回到 0），非 loop 夹到 [0, D]。任一参数非正/非有限或 localTime 为 NaN 时返回 0。
        /// Pure source-time mapping shared by runtime sampling and the inspector preview.
        /// </summary>
        internal static double ComputeSourceTime(double localTime, double naturalDuration, double nodeLength,
            double multiplier, bool loop)
        {
            if (double.IsNaN(localTime) || localTime <= 0.0 ||
                !(naturalDuration > 0.0) || double.IsInfinity(naturalDuration) ||
                !(nodeLength > 0.0) || double.IsInfinity(nodeLength) ||
                !(multiplier > 0.0) || double.IsInfinity(multiplier))
            {
                return 0.0;
            }

            var source = localTime * multiplier * naturalDuration / nodeLength;
            if (double.IsNaN(source) || double.IsInfinity(source) || source <= 0.0)
            {
                return 0.0;
            }

            if (loop)
            {
                // 加极小 epsilon 让 t=L 等精确到 D 的点稳定回绕到 0，而不是停在末帧。
                source -= Math.Floor(source / naturalDuration + 1e-9) * naturalDuration;
                if (source < 0.0 || source >= naturalDuration)
                {
                    source = 0.0;
                }

                return source;
            }

            return source >= naturalDuration ? naturalDuration : source;
        }

        /// <summary>
        /// 校验：clip 空路径 → Error；speedMultiplier 非正/非有限 → Error；有目标且目标缺 Animator → Error
        /// （编辑器校验无目标时不报目标相关错误，运行时编译传入真实目标再报）。所有问题带 nodeId 与轨道/节点定位。
        /// </summary>
        public override void Validate(ActNodeValidationContext context)
        {
            if (clip == null || string.IsNullOrWhiteSpace(clip.assetPath))
            {
                context.Error(EmptyPathMessage);
            }

            if (!(speedMultiplier > 0f) || float.IsInfinity(speedMultiplier))
            {
                context.Error("speedMultiplier 必须为正的有限数值：当前 " +
                              speedMultiplier.ToString(CultureInfo.InvariantCulture));
            }

            if (context.Target != null && context.Target.GetComponent<Animator>() == null)
            {
                context.Error(MissingAnimatorMessage);
            }
        }

        /// <summary>
        /// 为一次会话创建独立的动画运行时：解析目标 Animator、向会话级 <see cref="ActAnimationClipLedger"/> 登记 clip 地址
        /// （同地址共享一次加载）；不修改节点数据。编译期错误（无目标/无会话/缺 Animator/空路径/非法 speedMultiplier/
        /// 无加载器）通过 <see cref="ActNodeCompileContext.Error"/> 报告并返回惰性运行时。
        /// </summary>
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            if (context == null)
            {
                return new InactiveRuntime();
            }

            if (context.Target == null)
            {
                context.Error("没有目标 GameObject（无法驱动 Animator）");
                return new InactiveRuntime();
            }

            var node = context.Node as ActAnimationNode;
            if (node == null || context.Playback == null)
            {
                context.Error("没有播放会话（无法驱动动画片段）");
                return new InactiveRuntime();
            }

            var animator = context.Target.GetComponent<Animator>();
            if (animator == null)
            {
                context.Error(MissingAnimatorMessage);
                return new InactiveRuntime();
            }

            var rawAddress = node.clip == null ? null : node.clip.assetPath;
            if (string.IsNullOrWhiteSpace(rawAddress))
            {
                context.Error(EmptyPathMessage);
                return new InactiveRuntime();
            }

            if (!(node.speedMultiplier > 0f) || float.IsInfinity(node.speedMultiplier))
            {
                context.Error("speedMultiplier 必须为正的有限数值：当前 " +
                              node.speedMultiplier.ToString(CultureInfo.InvariantCulture));
                return new InactiveRuntime();
            }

            if (context.Loader == null)
            {
                context.Error("没有可用的资源加载器：动画片段节点需要通过 IAssetLoader 准备 clip");
                return new InactiveRuntime();
            }

            var ledger = context.Playback.FindPass<ActAnimationClipLedger>();
            if (ledger == null)
            {
                ledger = new ActAnimationClipLedger(context.Loader);
                context.Playback.AddPass(ledger);
            }

            var address = rawAddress.Trim();
            var slot = ledger.Acquire(address);
            return new AnimationRuntime(context, node, animator, ledger, slot, address);
        }

        private sealed class InactiveRuntime : ActNodeRuntime
        {
        }

        /// <summary>
        /// 单个节点的运行时状态：Prepare 等待账本就绪；OnEnter 接管 Animator 并建一次手动 PlayableGraph；
        /// OnTick 只 SetTime + Evaluate(0)（零分配）；OnExit/Dispose 销毁图并恢复原 Animator 状态。
        /// </summary>
        private sealed class AnimationRuntime : ActNodeRuntime
        {
            private ActNodeCompileContext _context;
            private ActAnimationNode _node;
            private Animator _animator;
            private readonly ActAnimationClipLedger _ledger;
            private readonly int _slot;
            private readonly string _address;

            private PlayableGraph _graph;
            private AnimationClipPlayable _clipPlayable;
            private AnimationPlayableOutput _output;
            private bool _graphValid;
            private bool _entered;
            private bool _stateCaptured;
            private bool _disposed;
            private float _naturalDuration;
            private RuntimeAnimatorController _originalController;
            private bool _originalEnabled;
            private bool _originalApplyRootMotion;
            private AnimatorCullingMode _originalCullingMode;

            public AnimationRuntime(ActNodeCompileContext context, ActAnimationNode node, Animator animator,
                ActAnimationClipLedger ledger, int slot, string address)
            {
                _context = context;
                _node = node;
                _animator = animator;
                _ledger = ledger;
                _slot = slot;
                _address = address;
            }

            public override void Prepare(Action<bool> complete)
            {
                if (_disposed)
                {
                    complete?.Invoke(false);
                    return;
                }

                _ledger.Prepare(_slot, (ok, detail) => OnLedgerSettled(ok, detail, complete));
            }

            private void OnLedgerSettled(bool ok, string detail, Action<bool> complete)
            {
                if (_disposed)
                {
                    return;
                }

                if (!ok)
                {
                    var context = _context;
                    if (context != null)
                    {
                        context.Error("动画片段加载失败：无法加载 AnimationClip '" + _address + "'（" +
                                      (string.IsNullOrEmpty(detail) ? "加载失败回调" : detail) + "）");
                    }

                    complete?.Invoke(false);
                    return;
                }

                var clip = _ledger.GetClip(_slot);
                if (clip == null)
                {
                    if (_context != null)
                    {
                        _context.Error("动画片段加载失败：无法加载 AnimationClip '" + _address + "'（加载器返回了空资源）");
                    }

                    complete?.Invoke(false);
                    return;
                }

                _naturalDuration = clip.length;
                if (!(_naturalDuration > 0f) && _context != null)
                {
                    _context.Warning("动画片段自然时长为 0：clip 为空片段或没有动画曲线；源时间将保持为 0（" + _address + "）");
                }

                complete?.Invoke(true);
            }

            public override void OnEnter(float localTime)
            {
                if (_disposed)
                {
                    return;
                }

                if (_entered)
                {
                    Sample(localTime);
                    return;
                }

                if (_animator == null)
                {
                    // 运行期目标/Animator 被销毁：抛出让内核记录定位 Error 并让 Runner 进入 Error。
                    throw new InvalidOperationException(MissingAnimatorMessage);
                }

                var clip = _ledger.GetClip(_slot);
                if (clip == null)
                {
                    throw new InvalidOperationException("动画片段尚未就绪：不能进入动画区间（" + _address + "）");
                }

                try
                {
                    TakeOver(clip);
                }
                catch (Exception exception)
                {
                    Restore();
                    throw new InvalidOperationException("动画片段接管 Animator 失败：" + exception.Message, exception);
                }

                _entered = true;
                Sample(localTime);
            }

            public override void OnTick(float localTime, float deltaTime)
            {
                if (!_entered || _disposed)
                {
                    return;
                }

                Sample(localTime);
            }

            public override void OnExit(float localTime)
            {
                _entered = false;
                Restore();
            }

            public override void OnRoundReset()
            {
                // 内核在回绕/重建前已先静默退出活动节点（OnExit 恢复 Animator）；这里只做幂等清理兜底。
                _entered = false;
                Restore();
            }

            public override void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _entered = false;
                Restore();
                _context = null;
                _node = null;
                _animator = null;
            }

            private void TakeOver(AnimationClip clip)
            {
                _originalController = _animator.runtimeAnimatorController;
                _originalEnabled = _animator.enabled;
                _originalApplyRootMotion = _animator.applyRootMotion;
                _originalCullingMode = _animator.cullingMode;
                _stateCaptured = true;

                _animator.runtimeAnimatorController = null;
                _animator.applyRootMotion = false;
                _animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                _animator.enabled = true;

                _graph = PlayableGraph.Create(GraphName);
                _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                _clipPlayable = AnimationClipPlayable.Create(_graph, clip);
                _output = AnimationPlayableOutput.Create(_graph, OutputName, _animator);
                _output.SetSourcePlayable(_clipPlayable);
                _graph.Play();
                _graphValid = true;
                DiagnosticGraphsCreated++;
                DiagnosticActiveGraphs++;
            }

            private void Restore()
            {
                if (_graphValid)
                {
                    _graphValid = false;
                    if (_graph.IsValid())
                    {
                        _graph.Stop();
                        _graph.Destroy();
                    }

                    DiagnosticGraphsDestroyed++;
                    DiagnosticActiveGraphs--;
                }

                if (_stateCaptured)
                {
                    _stateCaptured = false;
                    if (_animator != null)
                    {
                        _animator.runtimeAnimatorController = _originalController;
                        _animator.enabled = _originalEnabled;
                        _animator.applyRootMotion = _originalApplyRootMotion;
                        _animator.cullingMode = _originalCullingMode;
                    }
                }

                _originalController = null;
            }

            /// <summary>按节点当前（实时读取）的 length/speedMultiplier/loop 计算源时间并手动采样。</summary>
            private void Sample(float localTime)
            {
                if (!_graphValid || _disposed)
                {
                    return;
                }

                var node = _node;
                var nodeLength = node != null ? (double)node.length : 0.0;
                var multiplier = node != null ? (double)node.speedMultiplier : 0.0;
                var loop = node != null && node.loop;
                var source = ComputeSourceTime(localTime, _naturalDuration, nodeLength, multiplier, loop);
                _clipPlayable.SetTime(source);
                _graph.Evaluate(0f);
                DiagnosticEvaluates++;
            }
        }
    }
}
