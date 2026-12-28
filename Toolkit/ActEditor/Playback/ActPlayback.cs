using System;
using System.Collections.Generic;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 会话级编译后处理通道：承载需要跨节点批处理的编译期结构（数值混合的通道缓冲、批量写入目标等）。
    /// 节点在 <see cref="ActNode.CreateRuntime"/> 中通过 <see cref="ActNodeCompileContext.Playback"/> 调用
    /// <see cref="ActPlayback.AddPass"/> 注册；必须在 <see cref="ActPlayback.Prepare"/> 之前完成注册。
    /// </summary>
    /// <remarks>
    /// 生命周期：注册 → <see cref="OnAfterEvaluate"/>（每个中间边界先结算 u=1 后、退出/进入前调用一次；
    /// 每次 Tick/Seek 末尾再调用一次）→ <see cref="OnRoundReset"/>（循环回绕或 Seek 重建前，清理按轮状态）→
    /// <see cref="Dispose"/>（停止/播完/失败；Dispose 前会对当前时刻再做一次 <see cref="OnAfterEvaluate"/> 以结算
    /// Keep/Restore 终态）。所有钩子都在主线程热路径调用，默认实现均为空；
    /// 除 <see cref="Dispose"/> 外实现必须不分配托管内存。中间边界为“先结算终值，再执行退出”提供落点：
    /// 结束节点在 <see cref="OnAfterEvaluate"/> 时仍计入组合，随后其 <c>OnExit</c> 才把它移除（Restore）或保留（Keep）。
    /// </remarks>
    public abstract class ActPlaybackPass : IDisposable
    {
        /// <summary>
        /// 一次求值结束（中间边界处为“活跃节点已按 u=1 结算、退出/进入尚未处理”；每次 Tick/Seek 末尾为全部边界与
        /// 目标时刻 Tick 之后）调用；通道在此按规范顺序合成并把最终值写入目标。
        /// Canonical slot order equals track asc → start asc → id.
        /// </summary>
        /// <param name="time">本次求值的绝对时间（秒）。Evaluated absolute time in seconds.</param>
        public virtual void OnAfterEvaluate(float time) { }

        /// <summary>循环回绕或 Seek 重建前调用：清空按轮保留（Keep latch）与临时通道状态。默认空实现。</summary>
        public virtual void OnRoundReset() { }

        /// <summary>固定物理步附加钩子（活跃节点各自的 <see cref="ActNodeRuntime.OnFixedStep"/> 之后调用）；默认空实现。</summary>
        public virtual void OnFixedStep(float fixedDeltaTime) { }

        /// <summary>会话结束（停止、播完、失败）时调用一次，释放缓冲与资源；必须幂等。</summary>
        public virtual void Dispose() { }
    }

    /// <summary>
    /// 纯 C# 的编译式稀疏求值内核：一次 <see cref="Compile"/> 完成结构校验、规范排序、节点运行时创建、
    /// 预排序边界表与缓冲分配；<see cref="Prepare"/> 等待节点异步准备；<see cref="Advance"/> /
    /// <see cref="Seek"/> 只在活跃节点与进出边界上工作，稳态不扫描全部排期节点、不分配托管内存。
    /// Compiled sparse playback kernel (pure C#; no MonoBehaviour dependency).
    /// </summary>
    /// <remarks>
    /// <para><b>时间与边界：</b>节点区间为半开区间 <c>[start, end)</c>。边界表按
    /// (time asc, End before Start, 规范槽位 asc) 预排序；规范槽位即 (轨道升序 → start 升序 → id 序数升序)。
    /// 一次 Tick 可跨多个边界：在每个中间边界先对所有活跃节点按 u=1/当前局部时间结算，再处理退出/进入；
    /// 退出节点在 <see cref="ActNodeRuntime.OnExit"/> 前必然已经收到局部时间 = length 的 <see cref="ActNodeRuntime.OnTick"/>。
    /// 每次 OnTick 的 deltaTime 是该节点相对上一次 OnTick 的局部时间增量：一次 Advance 内的边界结算会按段给出，
    /// 各段之和等于该节点 localTime 的推进量（进入时以局部时间 0 为基准，Seek/回绕后重新计起）。
    /// 大步长与小步长得到的最终活跃集与节点状态一致；事件键只按边界各触发一次。</para>
    /// <para><b>零分配：</b><see cref="Advance"/>、<see cref="Seek"/>、<see cref="PhysicsStep"/> 不创建集合、
    /// 不装箱、不反射、不拼字符串；分配只发生在 <see cref="Compile"/> 与 <see cref="Prepare"/>。</para>
    /// <para><b>所有权：</b>内核持有节点运行时与通道；<see cref="Dispose"/> 会先按当前时间静默退出活动节点、
    /// 让通道结算 Keep/Restore 终态，再释放所有运行时与通道。加载器由调用方（<see cref="ActRunner"/>）持有与归还。
    /// 不修改共享 <see cref="ActAsset"/>；同一资产可同时被多个会话播放。</para>
    /// <para><b>Seek：</b>默认静默重建到目标时间（不派发事件回调、不补发一次性进入冲量——<see cref="IsSeeking"/> 为 true），
    /// 活动集与从 0 正向推进到该时刻一致；<c>dispatchEvents: true</c> 时按时间顺序对跨越的边界派发事件。</para>
    /// </remarks>
    [System.CLSCompliant(false)]
    public sealed class ActPlayback : IDisposable
    {
        private struct NodeEntry
        {
            public int TrackIndex;
            public int NodeIndex;
            public ActNode Node;
        }

        private struct Boundary
        {
            public float Time;
            public int Node;
            public bool IsStart;
        }

        /// <summary>
        /// 准备阶段传给节点的校验问题写入闸门：会话失败/释放后封口，迟到的异步回调即使调用
        /// <see cref="ActNodeCompileContext.Error"/> 也不会再修改已结束会话的问题列表。
        /// Problem sink handed to prepare-time contexts; sealed once the session is disposed/failed so
        /// late async callbacks cannot mutate the finished session state.
        /// </summary>
        private sealed class GuardedProblemSink : ICollection<ActProblem>
        {
            private readonly ActPlayback _owner;

            public GuardedProblemSink(ActPlayback owner)
            {
                _owner = owner;
            }

            public int Count => _owner._problems.Count;

            public bool IsReadOnly => true;

            public void Add(ActProblem item)
            {
                if (_owner._acceptProblems)
                {
                    _owner._problems.Add(item);
                }
            }

            public void Clear() { }

            public bool Contains(ActProblem item) => _owner._problems.Contains(item);

            public void CopyTo(ActProblem[] array, int arrayIndex) => _owner._problems.CopyTo(array, arrayIndex);

            public bool Remove(ActProblem item) => false;

            public IEnumerator<ActProblem> GetEnumerator() => _owner._problems.GetEnumerator();

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        // 小步长累加（如 27 × 0.1f）可能落在 Duration 前若干 ULP；与末尾距离在此相对容差内按到达末尾处理，
        // 保证“小步推进到末尾”与“大步一步到末尾”得到相同的退出/结算结果。
        internal const float DurationSnapTolerance = 1e-5f;

        private static readonly Comparison<Boundary> BoundaryComparison = CompareBoundaries;
        private static readonly Comparison<NodeEntry> NodeEntryComparison = CompareNodeEntries;

        private readonly GameObject _target;
        private readonly ActRunner _runner;
        private readonly IAssetLoader _loader;
        private readonly List<ActProblem> _problems = new List<ActProblem>();
        private readonly GuardedProblemSink _problemSink;
        private readonly List<ActPlaybackPass> _passes = new List<ActPlaybackPass>();

        private ActNodeRuntime[] _runtimes = Array.Empty<ActNodeRuntime>();
        private int[] _trackIndices = Array.Empty<int>();
        private int[] _nodeIndices = Array.Empty<int>();
        private string[] _nodeIds = Array.Empty<string>();
        private float[] _starts = Array.Empty<float>();
        private float[] _lengths = Array.Empty<float>();
        private float[] _ends = Array.Empty<float>();
        private float[] _lastTickLocalTimes = Array.Empty<float>();
        private int[] _activeSlots = Array.Empty<int>();
        private int[] _nodeActiveSlot = Array.Empty<int>();
        private Boundary[] _boundaries = Array.Empty<Boundary>();
        private bool[] _prepareCompleted = Array.Empty<bool>();
        private int[] _prepareProblemStart = Array.Empty<int>();
        private bool[] _disabled = Array.Empty<bool>();

        private int _nodeCount;
        private int _disabledCount;
        private int _boundaryCount;
        private int _boundaryCursor;
        private int _activeCount;
        private bool _activeOrderDirty;
        private float _duration;
        private float _time;
        private bool _firstEvaluation = true;
        private bool _compiled;
        private bool _prepared;
        private bool _preparing;
        private bool _failed;
        private bool _disposed;
        private readonly bool _editModePreview;
        private bool _dispatchEvents;
        private bool _suppressDispatch;
        private bool _seeking;
        private bool _evaluating;
        private bool _runtimeError;
        private int _generation;
        private int _prepareGeneration;
        private int _prepareRemaining;
        private Action<ActPlayback> _onPrepared;
        private bool _acceptProblems = true;
        private int _round = 1;

        // ------------------------------------------------------------------ 公共属性

        /// <summary>本次会话的目标 GameObject（编译时必填）。Target GameObject of this session.</summary>
        public GameObject Target => _target;

        /// <summary>所属 Runner；纯内核/预览驱动可传 null。Owning runner, or null for standalone kernel use.</summary>
        public ActRunner Runner => _runner;

        /// <summary>编译时传入的加载器；可为 null（不加载资源的节点不受影响）。Loader borrowed for this session; may be null.</summary>
        public IAssetLoader Loader => _loader;

        /// <summary>本次会话的总时长（所有节点 end 最大值；失败或空 Act 为 0）。Total duration in seconds.</summary>
        public float Duration => _duration;

        /// <summary>当前求值时刻（秒，0..Duration）。Current evaluation time in seconds.</summary>
        public float Time => _time;

        /// <summary>按规范顺序编译的节点总数。Number of compiled nodes in canonical order.</summary>
        public int NodeCount => _nodeCount;

        /// <summary>当前活跃节点数（便于测试/诊断，O(1)）。Currently active node count.</summary>
        public int ActiveCount => _activeCount;

        /// <summary>是否还有节点在异步准备。Whether asynchronous preparation is still pending.</summary>
        public bool IsPreparing => _preparing;

        /// <summary>准备是否全部成功完成。Whether preparation succeeded.</summary>
        public bool IsPrepared => _prepared;

        /// <summary>会话是否已释放。Whether the session has been disposed.</summary>
        public bool IsDisposed => _disposed;

        /// <summary>当前是否处于 Seek 重建中（供需要跳过一次性进入冲量的节点判断）。Whether a silent/seek rebuild is in progress.</summary>
        public bool IsSeeking => _seeking;

        /// <summary>是否存在任一 Error（节点局部或整条 Act）；供 UI/测试读取，判定是否阻塞请用 <see cref="HasBlockingErrors"/>。</summary>
        public bool HasErrors => HasErrorProblems();

        /// <summary>
        /// 是否存在阻塞整条 Act 预览/播放的 Error（仅 <see cref="ActProblemScope.Act"/> 范围：结构/全局错误）。
        /// 节点局部 Error 只禁用该节点（见 <see cref="DisabledNodeCount"/> / <see cref="IsNodeDisabled"/>），不阻塞。
        /// Whether any Act-scope (structural/global) error blocks the whole session.
        /// </summary>
        public bool HasBlockingErrors => HasBlockingErrorProblems();

        /// <summary>被禁用并跳过的节点数：节点配置/绑定/资源/运行期错误，创建或准备失败，或运行期钩子抛异常。Nodes disabled and skipped.</summary>
        public int DisabledNodeCount => _disabledCount;

        /// <summary>
        /// 规范槽位节点是否已被禁用（不进入边界调度、不执行 OnEnter/OnTick/OnExit 等）。越界返回 false。
        /// Whether the node at the canonical slot is disabled and skipped; false when out of range.
        /// </summary>
        public bool IsNodeDisabled(int slot) => slot >= 0 && slot < _nodeCount && _disabled[slot];

        /// <summary>
        /// 本次会话是否由「仅 EditMode 确定性预览」创建：为 true 时仅 Play 模式执行的节点（音效/特效/受力）在
        /// <c>CreateRuntime</c> 中被告知 <see cref="ActNodeCompileContext.IsEditModePreview"/> 并跳过资源准备与运行时，
        /// 只做校验；动画/Transform/数值/事件仍真实求值。默认 false（真实运行时 / Play 模式预览）。
        /// Whether this session is an EditMode-only deterministic preview (Play-mode-only nodes skip loading/execution).
        /// </summary>
        public bool IsEditModePreview => _editModePreview;

        /// <summary>
        /// 是否有通道（<see cref="ActPlaybackPass"/>）抛出全局异常（Runner 据此进入 Error）。节点钩子异常只禁用该节点并记
        /// Node 范围 Error，不会置位本标志。异常路径才为 true。Whether a global pass fault irrecoverably failed the session.
        /// </summary>
        public bool HasRuntimeError => _runtimeError;

        /// <summary>校验、编译准备与运行期问题（含 Warning）；按发现顺序。Problems in discovery order; caller may read anytime.</summary>
        public IReadOnlyList<ActProblem> Problems => _problems;

        /// <summary>
        /// 内核级事件回调（事件键节点派发时按 <see cref="ActEventContext"/> 调用）。<see cref="ActRunner"/> 会把它
        /// 桥接到按 key 订阅；预览驱动也可以直接设置它在不通知业务订阅者的情况下收集事件。
        /// Kernel event sink; the runner bridges it to typed subscribers, preview drivers may set it directly.
        /// </summary>
        public ActEventCallback EventCallback { get; set; }

        // ------------------------------------------------------------------ 编译

        private ActPlayback(GameObject target, ActRunner runner, IAssetLoader loader, bool editModePreview)
        {
            _target = target;
            _runner = runner;
            _loader = loader;
            _editModePreview = editModePreview;
            _problemSink = new GuardedProblemSink(this);
        }

        /// <summary>
        /// 编译一份 Act 为可准备会话：执行 <see cref="ActValidator.Validate"/>（含节点自定义校验）、按规范顺序收集节点、
        /// 一次性创建全部节点运行时并建立边界表与活跃缓冲。只读资产、不修改任何节点数据。
        /// 只有 Act 范围（结构/全局）Error 才会使编译失败（<see cref="HasBlockingErrors"/> 为 true，<c>Duration = 0</c>）；
        /// 节点局部 Error（校验 / CreateRuntime 抛异常、返回 null 或报告 Error）只把该节点禁用并跳过（<see cref="IsNodeDisabled"/>），
        /// 其余节点照常编译；<see cref="HasErrors"/> 仍能为 true。不抛出异常。
        /// </summary>
        /// <param name="asset">要播放的 Act；不得修改。Act to compile; never mutated.</param>
        /// <param name="target">动作目标 GameObject，必填。Target GameObject (required).</param>
        /// <param name="runner">所属 Runner 或 null（纯内核）。Owning runner or null.</param>
        /// <param name="loader">加载器或 null（无资源节点的场景）。Borrowed loader or null.</param>
        /// <param name="editModePreview">
        /// true 表示仅 EditMode 确定性预览会话：仅 Play 模式执行的节点只校验、不加载资源、不执行运行时（由节点依据
        /// <see cref="ActNodeCompileContext.IsEditModePreview"/> 自行跳过）；默认 false 为真实运行时语义。
        /// </param>
        public static ActPlayback Compile(ActAsset asset, GameObject target, ActRunner runner, IAssetLoader loader,
            bool editModePreview = false)
        {
            var playback = new ActPlayback(target, runner, loader, editModePreview);
            playback.Build(asset);
            return playback;
        }

        private void Build(ActAsset asset)
        {
            if (asset == null)
            {
                _problems.Add(new ActProblem(ActProblemSeverity.Error, "没有可编译的 Act"));
                FailCompile();
                return;
            }

            if (_target == null)
            {
                _problems.Add(new ActProblem(ActProblemSeverity.Error, "没有目标 GameObject"));
                FailCompile();
                return;
            }

            var validation = ActValidator.Validate(asset, _target);
            _problems.AddRange(validation);
            if (HasBlockingErrorProblems() || asset.tracks == null)
            {
                FailCompile();
                return;
            }

            var total = 0;
            for (var t = 0; t < asset.tracks.Count; t++)
            {
                var track = asset.tracks[t];
                if (track == null || track.nodes == null)
                {
                    continue;
                }

                total += track.nodes.Count;
            }

            var entries = total == 0 ? Array.Empty<NodeEntry>() : new NodeEntry[total];
            var index = 0;
            for (var t = 0; t < asset.tracks.Count; t++)
            {
                var track = asset.tracks[t];
                if (track == null || track.nodes == null)
                {
                    continue;
                }

                for (var n = 0; n < track.nodes.Count; n++)
                {
                    entries[index++] = new NodeEntry
                    {
                        TrackIndex = t,
                        NodeIndex = n,
                        Node = track.nodes[n]
                    };
                }
            }

            if (total > 1)
            {
                Array.Sort(entries, NodeEntryComparison);
            }

            _nodeCount = total;
            _trackIndices = new int[total];
            _nodeIndices = new int[total];
            _nodeIds = new string[total];
            _starts = new float[total];
            _lengths = new float[total];
            _ends = new float[total];
            _lastTickLocalTimes = new float[total];
            _runtimes = new ActNodeRuntime[total];
            _activeSlots = new int[total];
            _nodeActiveSlot = new int[total];
            _disabled = total == 0 ? Array.Empty<bool>() : new bool[total];
            _disabledCount = 0;

            var duration = 0f;
            for (var i = 0; i < total; i++)
            {
                var entry = entries[i];
                var node = entry.Node;
                _trackIndices[i] = entry.TrackIndex;
                _nodeIndices[i] = entry.NodeIndex;
                _nodeIds[i] = node.id;
                _starts[i] = node.start;
                _lengths[i] = node.length;
                var end = node.start + node.length;
                _ends[i] = end;
                if (end > duration)
                {
                    duration = end;
                }

                _nodeActiveSlot[i] = -1;
                if (HasNodeErrorForSlot(i))
                {
                    // 节点自身的配置/绑定/校验 Error：只禁用并跳过该节点，不调用 CreateRuntime。
                    _disabled[i] = true;
                    _disabledCount++;
                }
            }

            _duration = duration;

            for (var i = 0; i < total; i++)
            {
                if (_disabled[i])
                {
                    continue;
                }

                var entry = entries[i];
                var node = entry.Node;
                var validationContext = new ActNodeValidationContext(_target, entry.TrackIndex, entry.NodeIndex,
                    node, _problemSink, _editModePreview);
                var compileContext = new ActNodeCompileContext(validationContext, _runner, _loader, this, i);
                var problemStart = _problems.Count;
                ActNodeRuntime runtime = null;
                var failed = false;
                try
                {
                    runtime = node.CreateRuntime(compileContext);
                }
                catch (Exception exception)
                {
                    _problems.Add(new ActProblem(ActProblemSeverity.Error,
                        "创建节点运行时异常：" + exception.Message, entry.TrackIndex, entry.NodeIndex, node.id,
                        ActProblemScope.Node));
                    failed = true;
                }

                if (!failed && HasBlockingErrorSince(problemStart))
                {
                    // 节点在 CreateRuntime 中报告了结构/全局 Error：阻塞整条 Act（已创建的运行时由 FailCompile 释放）。
                    _runtimes[i] = runtime;
                    FailCompile();
                    return;
                }

                if (!failed && runtime == null)
                {
                    _problems.Add(new ActProblem(ActProblemSeverity.Error, "节点未创建运行时（CreateRuntime 返回 null）",
                        entry.TrackIndex, entry.NodeIndex, node.id, ActProblemScope.Node));
                    failed = true;
                }
                else if (!failed && HasNodeErrorForSlotSince(problemStart, i))
                {
                    // CreateRuntime 期间报告了节点局部 Error：只禁用该节点（释放其运行时）。
                    failed = true;
                }

                if (failed)
                {
                    _disabled[i] = true;
                    _disabledCount++;
                    _runtimes[i] = null;
                    if (runtime != null)
                    {
                        DisposeDisabledRuntime(i, runtime);
                    }

                    continue;
                }

                _runtimes[i] = runtime;
            }

            if (HasBlockingErrorProblems())
            {
                FailCompile();
                return;
            }

            // 只有未被禁用的节点进入边界调度；Duration 仍按全部节点（含被禁用节点）的 end 计算。
            var boundaryCapacity = (total - _disabledCount) * 2;
            _boundaries = boundaryCapacity == 0 ? Array.Empty<Boundary>() : new Boundary[boundaryCapacity];
            var boundaryCount = 0;
            for (var i = 0; i < total; i++)
            {
                if (_disabled[i])
                {
                    continue;
                }

                _boundaries[boundaryCount++] = new Boundary { Time = _ends[i], Node = i, IsStart = false };
                _boundaries[boundaryCount++] = new Boundary { Time = _starts[i], Node = i, IsStart = true };
            }

            _boundaryCount = boundaryCount;
            if (_boundaryCount > 1)
            {
                Array.Sort(_boundaries, BoundaryComparison);
            }

            _compiled = true;
        }

        /// <summary>释放一个被禁用节点的运行时；Dispose 异常只记节点局部 Error，不阻塞其余节点。</summary>
        private void DisposeDisabledRuntime(int slot, ActNodeRuntime runtime)
        {
            try
            {
                runtime.Dispose();
            }
            catch (Exception exception)
            {
                AddNodeError(slot, "Dispose 异常：" + exception.Message);
            }
        }

        private void FailCompile()
        {
            _failed = true;
            _compiled = false;
            _acceptProblems = false;
            _duration = 0f;
            _boundaryCount = 0;
            DisposeRuntimes();
            DisposePasses();
        }

        /// <summary>
        /// 启动准备阶段：依次调用每个节点运行时的 <see cref="ActNodeRuntime.Prepare"/>（可能同步完成）。
        /// 全部就绪后回调一次 <paramref name="onPrepared"/>；单个节点准备失败/抛异常/报告节点局部 Error 时只禁用该节点
        /// （释放其运行时）并继续等其余节点；只有结构/全局（Act 范围）Error 才使准备整体失败、释放全部资源。
        /// 返回 true 表示准备已在本次调用内结算（回调已同步触发），false 表示仍在等待异步回调。
        /// 准备被阻塞性错误否决后 <see cref="IsPrepared"/> 为 false、<see cref="HasBlockingErrors"/> 为 true。
        /// </summary>
        public bool Prepare(Action<ActPlayback> onPrepared)
        {
            if (_disposed || _failed || _prepared || _compiled == false)
            {
                if (onPrepared != null)
                {
                    onPrepared(this);
                }

                return true;
            }

            if (_preparing)
            {
                return false;
            }

            _onPrepared = onPrepared;
            _preparing = true;
            _prepareGeneration = ++_generation;
            _prepareRemaining = _nodeCount - _disabledCount;
            _prepareCompleted = new bool[_nodeCount];
            _prepareProblemStart = new int[_nodeCount];

            if (_prepareRemaining == 0)
            {
                FinishPreparing();
                return true;
            }

            for (var i = 0; i < _nodeCount; i++)
            {
                if (_disposed || !_preparing)
                {
                    break;
                }

                if (_disabled[i])
                {
                    _prepareCompleted[i] = true;
                    continue;
                }

                var generation = _prepareGeneration;
                var nodeIndex = i;
                _prepareProblemStart[i] = _problems.Count;
                try
                {
                    _runtimes[i].Prepare(ok => OnNodePrepared(generation, nodeIndex, ok));
                }
                catch (Exception exception)
                {
                    OnNodePrepareThrew(generation, nodeIndex, exception);
                }

                if (_preparing && HasBlockingErrorProblems())
                {
                    FailPreparing();
                    break;
                }
            }

            return !_preparing;
        }

        private void OnNodePrepareThrew(int generation, int nodeIndex, Exception exception)
        {
            if (_disposed || generation != _prepareGeneration || !_preparing || _prepareCompleted[nodeIndex])
            {
                return;
            }

            AddNodeError(nodeIndex, "节点准备异常：" + exception.Message);
            OnNodePrepared(generation, nodeIndex, false);
        }

        private void OnNodePrepared(int generation, int nodeIndex, bool success)
        {
            if (_disposed || generation != _prepareGeneration || !_preparing || _prepareCompleted[nodeIndex])
            {
                return;
            }

            _prepareCompleted[nodeIndex] = true;

            // 任何节点在准备阶段报告了结构/全局 Error：整条 Act 准备失败（仍走 FailPreparing）。
            if (HasBlockingErrorProblems())
            {
                FailPreparing();
                return;
            }

            var reportedError = HasNodeErrorForSlotSince(_prepareProblemStart[nodeIndex], nodeIndex);
            if (!success || reportedError)
            {
                if (!reportedError)
                {
                    _problems.Add(new ActProblem(ActProblemSeverity.Error, "节点准备失败",
                        _trackIndices[nodeIndex], _nodeIndices[nodeIndex], _nodeIds[nodeIndex],
                        ActProblemScope.Node));
                }

                // 只禁用该节点：释放其运行时并继续等待其余节点；全部就绪后照常进入 Playing。
                DisablePreparedNode(nodeIndex);
                _prepareRemaining--;
                if (_prepareRemaining <= 0)
                {
                    FinishPreparing();
                }

                return;
            }

            _prepareRemaining--;
            if (_prepareRemaining <= 0)
            {
                FinishPreparing();
            }
        }

        /// <summary>准备失败的节点：标记禁用、置空并释放其运行时；其余节点继续准备。</summary>
        private void DisablePreparedNode(int nodeIndex)
        {
            if (_disabled[nodeIndex])
            {
                return;
            }

            _disabled[nodeIndex] = true;
            _disabledCount++;
            var runtime = _runtimes[nodeIndex];
            _runtimes[nodeIndex] = null;
            if (runtime != null)
            {
                DisposeDisabledRuntime(nodeIndex, runtime);
            }
        }

        /// <summary>从 <paramref name="startIndex"/> 起是否新增了该节点的节点局部 Error（不改 _runtimeError）。</summary>
        private bool HasNodeErrorForSlotSince(int startIndex, int nodeIndex)
        {
            var track = _trackIndices[nodeIndex];
            var local = _nodeIndices[nodeIndex];
            for (var i = Mathf.Max(0, startIndex); i < _problems.Count; i++)
            {
                var problem = _problems[i];
                if (problem.IsError && !problem.BlocksPlayback && problem.TrackIndex == track &&
                    problem.NodeIndex == local)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>规范槽位节点在已收集的问题中是否已有节点局部 Error。</summary>
        private bool HasNodeErrorForSlot(int slot)
        {
            var track = _trackIndices[slot];
            var local = _nodeIndices[slot];
            for (var i = 0; i < _problems.Count; i++)
            {
                var problem = _problems[i];
                if (problem.IsError && !problem.BlocksPlayback && problem.TrackIndex == track &&
                    problem.NodeIndex == local)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>从 <paramref name="startIndex"/> 起是否新增了阻塞整条 Act 的 Error（Act 范围）。</summary>
        private bool HasBlockingErrorSince(int startIndex)
        {
            for (var i = Mathf.Max(0, startIndex); i < _problems.Count; i++)
            {
                if (_problems[i].BlocksPlayback)
                {
                    return true;
                }
            }

            return false;
        }

        private void FinishPreparing()
        {
            _preparing = false;
            _prepared = true;
            _dispatchEvents = true;
            ++_generation;
            var callback = _onPrepared;
            _onPrepared = null;
            if (callback != null)
            {
                callback(this);
            }
        }

        private void FailPreparing()
        {
            _preparing = false;
            _prepared = false;
            _failed = true;
            _acceptProblems = false;
            ++_generation;
            DisposeRuntimes();
            DisposePasses();
            var callback = _onPrepared;
            _onPrepared = null;
            if (callback != null)
            {
                callback(this);
            }
        }

        // ------------------------------------------------------------------ 推进 / 边界调度

        /// <summary>
        /// 推进 <paramref name="deltaTime"/> 秒（调用方已乘 Speed 并处理 Loop 回绕；本内核不循环，超出 Duration 的时间被钳制到末尾）。
        /// 只遍历活跃节点与 (旧时刻, 新时刻] 内发生的边界事件；稳态 0 B 托管分配。
        /// </summary>
        public void Advance(float deltaTime)
        {
            if (_disposed || !_prepared || _evaluating || _runtimeError)
            {
                return;
            }

            if (float.IsNaN(deltaTime) || deltaTime < 0f)
            {
                deltaTime = 0f;
            }

            var target = _time + deltaTime;
            var snap = DurationSnapTolerance * Mathf.Max(1f, _duration);
            if (target > _duration || target >= _duration - snap)
            {
                target = _duration;
            }

            if (target <= _time && !_firstEvaluation)
            {
                return;
            }

            if (target < _time)
            {
                target = _time;
            }

            _evaluating = true;
            try
            {
                AdvanceTo(target);
            }
            finally
            {
                _evaluating = false;
            }
        }

        /// <summary>
        /// 推进到总时长末尾（不越过）：处理剩余全部边界并结算 u=1，等价于一次恰好落到 Duration 的推进，
        /// 用于 Loop/自然完成时避免 <c>time + (duration - time)</c> 的浮点舍入漏掉末尾边界。稳态 0 B 分配。
        /// Advances exactly to the end, processing every remaining boundary (robust against float rounding).
        /// </summary>
        public void AdvanceToEnd()
        {
            if (_disposed || !_prepared || _evaluating || _runtimeError)
            {
                return;
            }

            if (_time >= _duration && !_firstEvaluation)
            {
                return;
            }

            _evaluating = true;
            try
            {
                AdvanceTo(_duration);
            }
            finally
            {
                _evaluating = false;
            }
        }

        private void AdvanceTo(float target)
        {
            var hadBoundaryAtTarget = false;
            while (_boundaryCursor < _boundaryCount && !_runtimeError && !_disposed)
            {
                var boundaryTime = _boundaries[_boundaryCursor].Time;
                if (boundaryTime > target)
                {
                    break;
                }

                if (boundaryTime == target)
                {
                    // 即使该边界属于后来被禁用的节点，也要在 target 处结算其余活跃节点与通道。
                    hadBoundaryAtTarget = true;
                }

                _time = boundaryTime;
                var alreadySettled = boundaryTime < target;
                if (alreadySettled)
                {
                    // 先按 u=1 / 当前局部时间结算全部活跃节点并让通道合成终值，再处理退出/进入边界。
                    var hadActive = _activeCount > 0;
                    SettleActiveAt(boundaryTime);
                    if (_runtimeError || _disposed)
                    {
                        break;
                    }

                    if (hadActive)
                    {
                        FlushPasses(boundaryTime);
                        if (_runtimeError || _disposed)
                        {
                            break;
                        }
                    }
                }

                ProcessBoundariesAt(boundaryTime, alreadySettled);
            }

            if (!_disposed && !_runtimeError && (target > _time || hadBoundaryAtTarget || _firstEvaluation))
            {
                _time = target;
                SettleActiveAt(target);
                if (!_runtimeError && !_disposed)
                {
                    FlushPasses(target);
                }
            }

            if (!_disposed)
            {
                _time = target;
                _firstEvaluation = false;
            }
        }

        private void ProcessBoundariesAt(float boundaryTime, bool alreadySettled)
        {
            while (_boundaryCursor < _boundaryCount && !_runtimeError && !_disposed)
            {
                var boundary = _boundaries[_boundaryCursor];
                if (boundary.Time != boundaryTime)
                {
                    break;
                }

                var node = boundary.Node;
                if (_disabled[node])
                {
                    // 该节点在运行期被禁用（钩子异常等）：其后续边界直接跳过，不再调度。
                    _boundaryCursor++;
                    continue;
                }

                if (boundary.IsStart)
                {
                    AddActive(node);
                    InvokeEnter(node, 0f);
                }
                else
                {
                    var local = _lengths[node];
                    if (!alreadySettled)
                    {
                        InvokeTick(node, local);
                    }

                    if (!_disabled[node] && !_runtimeError && !_disposed)
                    {
                        InvokeExit(node, local);
                    }

                    RemoveActive(node);
                }

                _boundaryCursor++;
            }
        }

        /// <summary>
        /// 静默重建到 <paramref name="time"/>：等价于从 0 正向推进到该时刻的活跃集/节点状态（含按顺序结算的 Keep 前缀），
        /// 默认不派发事件回调（<paramref name="dispatchEvents"/> 为 true 时按时间顺序派发跨越的边界）。
        /// 节点进入/退出钩子仍会执行以重建运行时状态与通道；<see cref="IsSeeking"/> 在重建期间为 true。
        /// </summary>
        /// <returns>内核已准备且未释放时返回 true；否则 false。</returns>
        public bool Seek(float time, bool dispatchEvents = false)
        {
            if (_disposed || !_prepared || _evaluating)
            {
                return false;
            }

            if (float.IsNaN(time))
            {
                time = 0f;
            }

            if (time < 0f)
            {
                time = 0f;
            }
            else if (time > _duration)
            {
                time = _duration;
            }

            _evaluating = true;
            var previousSeeking = _seeking;
            var previousDispatch = _dispatchEvents;
            try
            {
                ExitAllActiveSilently();
                _time = 0f;
                _boundaryCursor = 0;
                _firstEvaluation = true;
                _runtimeError = false;
                ResetRoundState();
                _seeking = true;
                _dispatchEvents = dispatchEvents;
                AdvanceTo(time);
            }
            finally
            {
                _dispatchEvents = previousDispatch;
                _seeking = previousSeeking;
                _evaluating = false;
            }

            return !_disposed && !_runtimeError;
        }

        /// <summary>
        /// 循环回绕：在到达 Duration 并处理完最后一个边界后调用。静默退出任何残留活动节点、清理按轮状态、
        /// 把时刻与边界游标归零并让通道写出轮初基准；不重新创建运行时（Prepare 只做一次）。
        /// </summary>
        public void RewindRound()
        {
            if (_disposed || !_prepared || _evaluating)
            {
                return;
            }

            // 回绕先进入下一轮：RewindRound 之前派发的 Exit 事件仍属于上一轮，之后新轮次的 Enter 事件读到新轮次。
            _round++;
            _evaluating = true;
            try
            {
                ExitAllActiveSilently();
                _time = 0f;
                _boundaryCursor = 0;
                _firstEvaluation = true;
                _runtimeError = false;
                ResetRoundState();
                if (!_disposed && !_runtimeError)
                {
                    FlushPasses(0f);
                }
            }
            finally
            {
                _evaluating = false;
            }
        }

        private void AddActive(int node)
        {
            _nodeActiveSlot[node] = _activeCount;
            _activeSlots[_activeCount] = node;
            _activeCount++;
            _activeOrderDirty = true;
        }

        private void RemoveActive(int node)
        {
            var slot = _nodeActiveSlot[node];
            if (slot < 0)
            {
                return;
            }

            var last = _activeSlots[--_activeCount];
            if (slot < _activeCount)
            {
                _activeSlots[slot] = last;
                _nodeActiveSlot[last] = slot;
            }

            _nodeActiveSlot[node] = -1;
            _activeOrderDirty = true;
        }

        /// <summary>仅在活跃集变化后惰性把活跃槽位按规范顺序（槽位升序）排好；稳态 Tick 不排序、不分配。</summary>
        private void EnsureActiveOrder()
        {
            if (!_activeOrderDirty)
            {
                return;
            }

            if (_activeCount > 1)
            {
                // int[] 原位排序（IntroSort，O(k log k)），不分配托管内存、不调用用户比较器。
                Array.Sort(_activeSlots, 0, _activeCount);
            }

            for (var i = 0; i < _activeCount; i++)
            {
                _nodeActiveSlot[_activeSlots[i]] = i;
            }

            _activeOrderDirty = false;
        }

        private void SettleActiveAt(float time)
        {
            if (_activeCount == 0)
            {
                return;
            }

            EnsureActiveOrder();
            for (var i = 0; i < _activeCount; )
            {
                if (_disposed || _runtimeError)
                {
                    return;
                }

                var node = _activeSlots[i];
                InvokeTick(node, ClampLocal(time - _starts[node], node));
                if (_activeOrderDirty)
                {
                    // 某个节点 Tick 抛异常被禁用：RemoveActive 把末尾槽位换到 i，重排后继续处理 i（不跳过后继节点）。
                    EnsureActiveOrder();
                }
                else
                {
                    i++;
                }
            }
        }

        private float ClampLocal(float localTime, int node)
        {
            if (localTime < 0f)
            {
                return 0f;
            }

            var length = _lengths[node];
            return localTime > length ? length : localTime;
        }

        /// <summary>调用 OnEnter；返回是否抛异常（异常 → 只禁用该节点，其余节点继续）。</summary>
        private bool InvokeEnter(int node, float localTime)
        {
            var runtime = _runtimes[node];
            if (runtime == null)
            {
                return false;
            }

            _lastTickLocalTimes[node] = localTime;
            try
            {
                runtime.OnEnter(localTime);
                return false;
            }
            catch (Exception exception)
            {
                DisableNodeAfterFault(node, "OnEnter", exception, true);
                return true;
            }
        }

        /// <summary>
        /// 调用 OnTick（deltaTime 为相对本节点上一次 OnTick 的局部时间增量）；返回是否抛异常
        /// （异常 → 只禁用该节点，其余节点继续）。
        /// </summary>
        private bool InvokeTick(int node, float localTime)
        {
            var runtime = _runtimes[node];
            if (runtime == null)
            {
                return false;
            }

            var deltaTime = localTime - _lastTickLocalTimes[node];
            if (deltaTime < 0f)
            {
                deltaTime = 0f;
            }

            _lastTickLocalTimes[node] = localTime;
            try
            {
                runtime.OnTick(localTime, deltaTime);
                return false;
            }
            catch (Exception exception)
            {
                DisableNodeAfterFault(node, "OnTick", exception, true);
                return true;
            }
        }

        /// <summary>调用 OnExit；返回是否抛异常（异常 → 只禁用该节点，其余节点继续）。</summary>
        private bool InvokeExit(int node, float localTime)
        {
            var runtime = _runtimes[node];
            if (runtime == null)
            {
                return false;
            }

            try
            {
                runtime.OnExit(localTime);
                return false;
            }
            catch (Exception exception)
            {
                DisableNodeAfterFault(node, "OnExit", exception, false);
                return true;
            }
        }

        /// <summary>
        /// 运行期节点钩子（OnEnter/OnTick/OnExit/OnFixedStep/OnRoundReset）抛异常：只禁用该节点并记带定位的
        /// Node 范围 Error，其余节点照常执行；若该节点仍活跃则先尽力 OnExit 再 Dispose，随后 RemoveActive。
        /// 只在异常路径调用（字符串拼接与异常本身会分配，不影响稳态 0 B）。
        /// </summary>
        private void DisableNodeAfterFault(int node, string hook, Exception exception, bool tryExit)
        {
            if (_disabled[node])
            {
                return;
            }

            AddNodeError(node, hook + " 异常：" + exception.Message);
            var wasActive = _nodeActiveSlot[node] >= 0;
            _disabled[node] = true;
            _disabledCount++;
            var runtime = _runtimes[node];
            _runtimes[node] = null;

            if (runtime != null && wasActive && tryExit)
            {
                try
                {
                    runtime.OnExit(ClampLocal(_time - _starts[node], node));
                }
                catch (Exception exitException)
                {
                    AddNodeError(node, "OnExit 异常：" + exitException.Message);
                }
            }

            RemoveActive(node);
            if (runtime != null)
            {
                DisposeDisabledRuntime(node, runtime);
            }
        }

        /// <summary>追加一条带定位的节点局部 Error（不阻塞整条 Act）。</summary>
        private void AddNodeError(int node, string message)
        {
            _problems.Add(new ActProblem(ActProblemSeverity.Error, message, _trackIndices[node], _nodeIndices[node],
                _nodeIds[node], ActProblemScope.Node));
        }

        /// <summary>通道/全局错误（非节点局部）：阻塞整条会话并让 Runner 进入 Error。</summary>
        private void ReportRuntimeError(int node, string hook, Exception exception)
        {
            _runtimeError = true;
            if (node >= 0 && node < _nodeCount)
            {
                _problems.Add(new ActProblem(ActProblemSeverity.Error,
                    hook + " 异常：" + exception.Message, _trackIndices[node], _nodeIndices[node], _nodeIds[node],
                    ActProblemScope.Act));
            }
            else
            {
                _problems.Add(new ActProblem(ActProblemSeverity.Error, hook + " 异常：" + exception.Message));
            }
        }

        private void FlushPasses(float time)
        {
            for (var i = 0; i < _passes.Count; i++)
            {
                if (_disposed || _runtimeError)
                {
                    return;
                }

                try
                {
                    _passes[i].OnAfterEvaluate(time);
                }
                catch (Exception exception)
                {
                    ReportRuntimeError(-1, "通道求值", exception);
                    return;
                }
            }
        }

        private void ResetRoundState()
        {
            for (var i = 0; i < _nodeCount && !_disposed; i++)
            {
                if (_disabled[i])
                {
                    continue;
                }

                var runtime = _runtimes[i];
                if (runtime == null)
                {
                    continue;
                }

                try
                {
                    runtime.OnRoundReset();
                }
                catch (Exception exception)
                {
                    // 只禁用抛异常的节点，其余节点继续重置（通道异常仍算全局）。
                    DisableNodeAfterFault(i, "OnRoundReset", exception, false);
                }
            }

            for (var i = 0; i < _passes.Count && !_disposed; i++)
            {
                try
                {
                    _passes[i].OnRoundReset();
                }
                catch (Exception exception)
                {
                    ReportRuntimeError(-1, "通道轮次重置", exception);
                    return;
                }
            }
        }

        // ------------------------------------------------------------------ 固定物理步

        /// <summary>
        /// 固定物理步：按规范顺序对当前活跃节点调用 <see cref="ActNodeRuntime.OnFixedStep"/>，随后调用通道的
        /// <see cref="ActPlaybackPass.OnFixedStep"/>。<see cref="ActRunner.FixedUpdate"/> 仅在 Playing（未暂停、未停止）时调用；
        /// 手动测试可直接调用。不推进主时间轴、不改写边界游标、不分配；暂停/停止后不会补发。若某个节点或通道在
        /// 本步内把所属 <see cref="ActRunner"/> 暂停或停止（State 不再是 Playing），本步剩余节点与通道不再执行；
        /// 纯内核（无 Runner）不受此限制。
        /// </summary>
        public void PhysicsStep(float fixedDeltaTime)
        {
            if (_disposed || !_prepared || _evaluating || _runtimeError || !(fixedDeltaTime > 0f) || IsPhysicsStepInterrupted())
            {
                return;
            }

            if (_activeCount > 0)
            {
                EnsureActiveOrder();
                for (var i = 0; i < _activeCount; )
                {
                    if (_disposed || _runtimeError || IsPhysicsStepInterrupted())
                    {
                        return;
                    }

                    var node = _activeSlots[i];
                    var runtime = _runtimes[node];
                    if (runtime == null)
                    {
                        i++;
                        continue;
                    }

                    try
                    {
                        runtime.OnFixedStep(fixedDeltaTime);
                        i++;
                    }
                    catch (Exception exception)
                    {
                        // 只禁用抛异常的节点，本步其余活跃节点与通道继续执行。
                        DisableNodeAfterFault(node, "OnFixedStep", exception, true);
                        if (_activeOrderDirty)
                        {
                            EnsureActiveOrder();
                        }
                    }
                }
            }

            for (var i = 0; i < _passes.Count; i++)
            {
                if (_disposed || _runtimeError || IsPhysicsStepInterrupted())
                {
                    return;
                }

                try
                {
                    _passes[i].OnFixedStep(fixedDeltaTime);
                }
                catch (Exception exception)
                {
                    ReportRuntimeError(-1, "通道物理步", exception);
                    return;
                }
            }
        }

        /// <summary>
        /// 物理步是否已被中断：会话释放/运行期错误，或（有 Runner 时）节点/通道在同一个物理步内把 Runner 暂停/停止。
        /// 纯内核（<see cref="_runner"/> 为 null）只看释放与运行期错误。
        /// </summary>
        private bool IsPhysicsStepInterrupted()
        {
            return _disposed || _runtimeError || (_runner != null && _runner.State != ActRunnerState.Playing);
        }

        // ------------------------------------------------------------------ 事件与通道注册

        /// <summary>
        /// 注册一个会话级通道处理（数值混合等跨节点批处理）。必须在 <see cref="Prepare"/> 之前调用（通常在节点
        /// <c>CreateRuntime</c> 内）。同一个实例只注册一次；会话释放时按注册顺序 Dispose。
        /// </summary>
        public void AddPass(ActPlaybackPass pass)
        {
            if (pass == null)
            {
                throw new ArgumentNullException(nameof(pass));
            }

            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(ActPlayback));
            }

            if (_prepared || _preparing)
            {
                throw new InvalidOperationException("通道处理必须在 Prepare 之前注册。");
            }

            for (var i = 0; i < _passes.Count; i++)
            {
                if (ReferenceEquals(_passes[i], pass))
                {
                    return;
                }
            }

            _passes.Add(pass);
        }

        /// <summary>
        /// 在已注册的会话级通道中按类型查找第一个实例；没有时返回 null。供内置节点在
        /// <c>CreateRuntime</c> 中复用同一会话的共享通道（如数值混合器）；编译期 O(passes)，热路径不调用。
        /// Finds the first registered session pass of the given type, or null.
        /// </summary>
        internal T FindPass<T>() where T : class
        {
            for (var i = 0; i < _passes.Count; i++)
            {
                if (_passes[i] is T match)
                {
                    return match;
                }
            }

            return null;
        }

        /// <summary>
        /// 由事件类节点在进入/退出钩子中调用：在非静默、非抑制状态且已设置 <see cref="EventCallback"/> 时派发事件。
        /// 常规 Tick 与显式 Seek(dispatchEvents:true) 会派发；默认 Seek、停止退出、Seek 重建的内部重置不派发。
        /// </summary>
        /// <param name="key">事件 key。Event key.</param>
        /// <param name="nodeId">来源节点 id。Source node id.</param>
        /// <param name="phase">进入/退出相位。Enter or exit phase.</param>
        /// <param name="localTime">节点局部时间（秒）。Node-local time in seconds.</param>
        public void DispatchEvent(string key, string nodeId, ActEventPhase phase, float localTime)
        {
            if (_disposed || _suppressDispatch || !_dispatchEvents)
            {
                return;
            }

            var callback = EventCallback;
            if (callback == null)
            {
                return;
            }

            var context = new ActEventContext(key, nodeId, phase, _time, localTime, _runner, _target, _round);
            callback(in context);
        }

        // ------------------------------------------------------------------ 查询元数据（测试/诊断/后续节点）

        /// <summary>规范槽位对应的轨道下标；越界返回 -1。Track index for a canonical slot, or -1.</summary>
        public int GetTrackIndex(int slot) => slot >= 0 && slot < _nodeCount ? _trackIndices[slot] : -1;

        /// <summary>规范槽位在所属轨道内的原始节点下标；越界返回 -1。Original node index within track, or -1.</summary>
        public int GetNodeIndex(int slot) => slot >= 0 && slot < _nodeCount ? _nodeIndices[slot] : -1;

        /// <summary>规范槽位对应的节点 id；越界返回 null。Node id for a slot, or null.</summary>
        public string GetNodeId(int slot) => slot >= 0 && slot < _nodeCount ? _nodeIds[slot] : null;

        /// <summary>规范槽位对应的开始时间（秒）；越界返回 0。Node start time, or 0 when out of range.</summary>
        public float GetNodeStart(int slot) => slot >= 0 && slot < _nodeCount ? _starts[slot] : 0f;

        /// <summary>规范槽位对应的时长（秒）；越界返回 0。Node length, or 0 when out of range.</summary>
        public float GetNodeLength(int slot) => slot >= 0 && slot < _nodeCount ? _lengths[slot] : 0f;

        /// <summary>规范槽位对应的排他结束时间（秒）；越界返回 0。Node exclusive end time, or 0 when out of range.</summary>
        public float GetNodeEnd(int slot) => slot >= 0 && slot < _nodeCount ? _ends[slot] : 0f;

        /// <summary>规范槽位节点当前是否处于活跃集（O(1)）。Whether the node at the slot is currently active.</summary>
        public bool IsNodeActive(int slot) => slot >= 0 && slot < _nodeCount && _nodeActiveSlot[slot] >= 0;

        /// <summary>按节点 id 线性查找规范槽位；找不到返回 -1（仅诊断/测试用，不在热路径调用）。Finds a slot by node id, or -1.</summary>
        public int FindNodeSlot(string nodeId)
        {
            if (string.IsNullOrEmpty(nodeId))
            {
                return -1;
            }

            for (var i = 0; i < _nodeCount; i++)
            {
                if (string.Equals(_nodeIds[i], nodeId, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        // ------------------------------------------------------------------ 释放

        /// <summary>
        /// 释放会话：静默退出当前活动节点（局部时间 = 当前时刻 - start），让通道结算最终 Keep/Restore 状态，
        /// 再释放全部节点运行时与通道；幂等。无效化所有未完成的准备回调（迟到回调被忽略）。
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _evaluating = false;
            _acceptProblems = false;
            ++_generation;
            _preparing = false;
            _onPrepared = null;
            var wasPrepared = _prepared;
            _prepared = false;

            ExitAllActiveSilently();
            if (wasPrepared && _passes.Count > 0)
            {
                var passError = _runtimeError;
                _runtimeError = false;
                for (var i = 0; i < _passes.Count; i++)
                {
                    try
                    {
                        _passes[i].OnAfterEvaluate(_time);
                    }
                    catch (Exception exception)
                    {
                        _problems.Add(new ActProblem(ActProblemSeverity.Error, "停止结算异常：" + exception.Message));
                        break;
                    }
                }

                _runtimeError = _runtimeError || passError;
            }

            DisposeRuntimes();
            DisposePasses();
        }

        private void ExitAllActiveSilently()
        {
            if (_activeCount == 0)
            {
                return;
            }

            EnsureActiveOrder();
            var previousDispatch = _dispatchEvents;
            var previousSuppress = _suppressDispatch;
            _dispatchEvents = false;
            _suppressDispatch = true;
            for (var i = 0; i < _activeCount; )
            {
                var node = _activeSlots[i];
                var runtime = _runtimes[node];
                if (runtime == null)
                {
                    i++;
                    continue;
                }

                try
                {
                    runtime.OnExit(ClampLocal(_time - _starts[node], node));
                    i++;
                }
                catch (Exception exception)
                {
                    // 静默退出（Stop/Seek 重建/循环回绕）中 OnExit 抛异常的节点同样只禁用该节点。
                    DisableNodeAfterFault(node, "OnExit", exception, false);
                    if (_activeOrderDirty)
                    {
                        EnsureActiveOrder();
                    }
                }
            }

            _suppressDispatch = previousSuppress;
            _dispatchEvents = previousDispatch;
            for (var i = 0; i < _activeCount; i++)
            {
                _nodeActiveSlot[_activeSlots[i]] = -1;
            }

            _activeCount = 0;
            _activeOrderDirty = false;
        }

        private void DisposeRuntimes()
        {
            for (var i = 0; i < _runtimes.Length; i++)
            {
                var runtime = _runtimes[i];
                if (runtime == null)
                {
                    continue;
                }

                _runtimes[i] = null;
                try
                {
                    runtime.Dispose();
                }
                catch (Exception exception)
                {
                    _problems.Add(new ActProblem(ActProblemSeverity.Error, "Dispose 异常：" + exception.Message,
                        _trackIndices[i], _nodeIndices[i], _nodeIds[i], ActProblemScope.Node));
                }
            }
        }

        private void DisposePasses()
        {
            for (var i = 0; i < _passes.Count; i++)
            {
                try
                {
                    _passes[i].Dispose();
                }
                catch (Exception exception)
                {
                    _problems.Add(new ActProblem(ActProblemSeverity.Error, "通道释放异常：" + exception.Message));
                }
            }

            _passes.Clear();
        }

        // ------------------------------------------------------------------ 排序

        private static int CompareNodeEntries(NodeEntry left, NodeEntry right)
        {
            var byTrack = left.TrackIndex.CompareTo(right.TrackIndex);
            if (byTrack != 0)
            {
                return byTrack;
            }

            var byStart = left.Node.start.CompareTo(right.Node.start);
            if (byStart != 0)
            {
                return byStart;
            }

            var byId = string.CompareOrdinal(left.Node.id ?? string.Empty, right.Node.id ?? string.Empty);
            if (byId != 0)
            {
                return byId;
            }

            return left.NodeIndex.CompareTo(right.NodeIndex);
        }

        private static int CompareBoundaries(Boundary left, Boundary right)
        {
            var byTime = left.Time.CompareTo(right.Time);
            if (byTime != 0)
            {
                return byTime;
            }

            // End 先于 Start：同刻先退出旧区间，再进入新区间。
            var byKind = (left.IsStart ? 1 : 0).CompareTo(right.IsStart ? 1 : 0);
            if (byKind != 0)
            {
                return byKind;
            }

            return left.Node.CompareTo(right.Node);
        }

        private bool HasErrorProblems()
        {
            for (var i = 0; i < _problems.Count; i++)
            {
                if (_problems[i].IsError)
                {
                    return true;
                }
            }

            return false;
        }

        private bool HasBlockingErrorProblems()
        {
            for (var i = 0; i < _problems.Count; i++)
            {
                if (_problems[i].BlocksPlayback)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
