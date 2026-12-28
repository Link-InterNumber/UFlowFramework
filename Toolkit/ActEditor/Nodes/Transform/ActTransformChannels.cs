using System;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// Transform 节点的会话级通道写入器（一个 <see cref="ActPlaybackPass"/>）：把（空间, 通道）映射到 5 个独立的
    /// 属性通道，在每次求值结束按当前时间把活跃/Keep latch 的节点值写入目标 Transform，并让 Restore 通道回会话基准。
    /// Session-level Transform channel writer registered as an <see cref="ActPlaybackPass"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>通道与排序：</b>固定 5 个通道：Local Position → World Position → Local Euler → World Euler → Local Scale；
    /// 每次 flush 按该固定顺序写（同属性跨空间并行时后者覆盖前者）。World Scale 不是通道，校验阶段拒绝。</para>
    /// <para><b>基准：</b>每通道在每个会话第一次进入时读取一次当前值作为基准（“会话开始后首次进入该通道前的当前值”），
    /// 之后 Seek/循环重建都不重读；Restore 在节点退出后的下一次 flush 写回该基准。</para>
    /// <para><b>占用者：</b>同空间同通道重叠已被校验拒绝，故每通道任一时刻至多一个“占用者”（活跃或 Keep latch）。
    /// 新节点进入该通道会取代此前 Keep latch；Restore 退出后通道无占用者，下一次 flush 写回基准（不复活更早的 latch）。
    /// </para>
    /// <para><b>边界：</b>与内核配合：中间边界先 <c>OnTick(length, deltaTime)</c> 再由 <see cref="OnAfterEvaluate"/> 写 u=1 终值，
    /// 随后 <c>OnExit</c> 才移除/保留占用者；到时/大跨步一致。Loop/Seek 的 <see cref="OnRoundReset"/> 清空占用者
    /// （保留基准与 dirty 标记），下一次 flush 把此前写过的通道写回基准。停止时内核先退出活动节点并最后一次 flush：
    /// Restore 回基准，Keep 保留当前值（自然结束时为终值）。</para>
    /// <para><b>零分配：</b>缓冲在 <see cref="Register"/> 前按节点数分配；OnEnter/OnExit/OnAfterEvaluate/OnRoundReset
    /// 不分配托管内存、不反射、不装箱。</para>
    /// </remarks>
    internal sealed class ActTransformChannels : ActPlaybackPass
    {
        /// <summary>诊断计数：对目标 Transform 通道的实际写入次数（测试用来断言每个活跃节点每帧每通道只写一次）。</summary>
        internal static long DiagnosticChannelWrites;

        internal const int LocalPosition = 0;
        internal const int WorldPosition = 1;
        internal const int LocalEuler = 2;
        internal const int WorldEuler = 3;
        internal const int LocalScale = 4;
        internal const int ChannelCount = 5;

        private struct NodePlan
        {
            public int Channel;
            public Vector3 From;
            public Vector3 To;
            public AnimationCurve Curve;
            public ActTransformEndBehavior End;
            public float Start;
            public float Length;
        }

        private struct ChannelState
        {
            public Vector3 Baseline;
            public bool BaselineCaptured;
            public bool Dirty;
            public int Occupant; // -1 = none, otherwise pass-local node index.
            public byte OccupantState; // 0 = none, 1 = active, 2 = keep-latched.
        }

        private readonly Transform _target;
        private NodePlan[] _nodes;
        private int[] _nodeChannel;
        private Vector3[] _nodeLatch;
        private readonly ChannelState[] _channels = new ChannelState[ChannelCount];
        private int _nodeCount;
        private bool _disposed;

        public ActTransformChannels(ActPlayback playback, Transform target)
        {
            if (playback == null)
            {
                throw new ArgumentNullException(nameof(playback));
            }

            if (target == null)
            {
                throw new ArgumentNullException(nameof(target));
            }

            _target = target;
            var capacity = Math.Max(4, playback.NodeCount);
            _nodes = new NodePlan[capacity];
            _nodeChannel = new int[capacity];
            _nodeLatch = new Vector3[capacity];
            for (var channel = 0; channel < ChannelCount; channel++)
            {
                _channels[channel].Occupant = -1;
            }
        }

        /// <summary>
        /// 把（通道, 空间）映射到内部通道下标；非法枚举与 World + Scale 返回 false。
        /// Maps (channel, space) to an internal channel index, or false for invalid/unsupported combinations.
        /// </summary>
        internal static bool TryGetChannelIndex(ActTransformChannel channel, ActTransformSpace space, out int index)
        {
            switch (channel)
            {
                case ActTransformChannel.Position:
                    if (space == ActTransformSpace.Local)
                    {
                        index = LocalPosition;
                        return true;
                    }

                    if (space == ActTransformSpace.World)
                    {
                        index = WorldPosition;
                        return true;
                    }

                    break;
                case ActTransformChannel.EulerRotation:
                    if (space == ActTransformSpace.Local)
                    {
                        index = LocalEuler;
                        return true;
                    }

                    if (space == ActTransformSpace.World)
                    {
                        index = WorldEuler;
                        return true;
                    }

                    break;
                case ActTransformChannel.Scale:
                    if (space == ActTransformSpace.Local)
                    {
                        index = LocalScale;
                        return true;
                    }

                    // World Scale is read-only (lossyScale): intentionally unsupported.
                    break;
            }

            index = -1;
            return false;
        }

        /// <summary>通道的显示名（用于校验消息）。Display name of a channel for validation messages.</summary>
        internal static string DescribeChannel(ActTransformChannel channel)
        {
            switch (channel)
            {
                case ActTransformChannel.Position:
                    return "Position";
                case ActTransformChannel.EulerRotation:
                    return "Euler Rotation";
                case ActTransformChannel.Scale:
                    return "Scale";
                default:
                    return channel.ToString();
            }
        }

        /// <summary>编译期注册一个节点（按内核规范槽位顺序调用），返回它在通道写入器中的稳定下标。O(1)。</summary>
        public int Register(int channel, Vector3 from, Vector3 to, AnimationCurve curve,
            ActTransformEndBehavior end, float start, float length)
        {
            if (channel < 0 || channel >= ChannelCount)
            {
                throw new ArgumentOutOfRangeException(nameof(channel));
            }

            if (_nodeCount == _nodes.Length)
            {
                GrowNodes();
            }

            var index = _nodeCount++;
            _nodes[index] = new NodePlan
            {
                Channel = channel,
                From = from,
                To = to,
                Curve = curve,
                End = end,
                Start = start,
                Length = length
            };
            _nodeChannel[index] = channel;
            _nodeLatch[index] = Vector3.zero;
            return index;
        }

        private void GrowNodes()
        {
            var size = _nodes.Length * 2;
            Array.Resize(ref _nodes, size);
            Array.Resize(ref _nodeChannel, size);
            Array.Resize(ref _nodeLatch, size);
        }

        /// <summary>
        /// 节点进入区间：首次进入该通道时读取当前值作为会话基准；节点成为该通道的活跃占用者。
        /// 不直接写目标（本次求值末尾的 flush 按 u=0 写入，与其它通道统一）。
        /// </summary>
        public void OnNodeEnter(int index)
        {
            if (_disposed || index < 0 || index >= _nodeCount)
            {
                return;
            }

            var channel = _nodeChannel[index];
            var state = _channels[channel];
            if (!state.BaselineCaptured)
            {
                state.Baseline = ReadChannel(_target, channel);
                state.BaselineCaptured = true;
            }

            state.Occupant = index;
            state.OccupantState = 1;
            _channels[channel] = state;
        }

        /// <summary>
        /// 节点离开区间：Restore 清除占用者（下次 flush 写回基准）；Keep 记录离开时刻的当前值（自然退出为 u=1 终值，
        /// 中途 Stop 为当前位置）作为 latch 并保留占用。
        /// </summary>
        public void OnNodeExit(int index, float localTime)
        {
            if (_disposed || index < 0 || index >= _nodeCount)
            {
                return;
            }

            var channel = _nodeChannel[index];
            var state = _channels[channel];
            if (state.Occupant != index)
            {
                // 该节点已被同通道的新进入者取代（或未处于占用状态）：没有可结算的通道状态。
                return;
            }

            var plan = _nodes[index];
            if (plan.End == ActTransformEndBehavior.Keep)
            {
                var u = plan.Length > 0f ? localTime / plan.Length : 1f;
                _nodeLatch[index] = Evaluate(plan, u);
                state.OccupantState = 2;
            }
            else
            {
                state.Occupant = -1;
                state.OccupantState = 0;
            }

            _channels[channel] = state;
        }

        /// <summary>
        /// 每次求值结束：按固定通道顺序写出活跃节点的当前插值 / Keep latch，或把已无占用者的 dirty 通道写回基准。
        /// 稳态不分配；只遍历 5 个通道（不扫描未活跃节点）。
        /// </summary>
        public override void OnAfterEvaluate(float time)
        {
            if (_disposed || _target == null)
            {
                return;
            }

            for (var channel = 0; channel < ChannelCount; channel++)
            {
                var state = _channels[channel];
                if (state.OccupantState == 1)
                {
                    var plan = _nodes[state.Occupant];
                    var u = plan.Length > 0f ? (time - plan.Start) / plan.Length : 1f;
                    WriteChannel(_target, channel, Evaluate(plan, u));
                    DiagnosticChannelWrites++;
                    if (!state.Dirty)
                    {
                        state.Dirty = true;
                        _channels[channel] = state;
                    }
                }
                else if (state.OccupantState == 2)
                {
                    WriteChannel(_target, channel, _nodeLatch[state.Occupant]);
                    DiagnosticChannelWrites++;
                    if (!state.Dirty)
                    {
                        state.Dirty = true;
                        _channels[channel] = state;
                    }
                }
                else if (state.Dirty)
                {
                    WriteChannel(_target, channel, state.Baseline);
                    DiagnosticChannelWrites++;
                    state.Dirty = false;
                    _channels[channel] = state;
                }
            }
        }

        /// <summary>
        /// 循环回绕或 Seek 重建前：清空全部占用者与 Keep latch，但保留会话基准与 dirty 标记；
        /// 下一次 flush 会把此前写过的通道写回基准（每轮/每次重建都从基准出发）。
        /// </summary>
        public override void OnRoundReset()
        {
            if (_disposed)
            {
                return;
            }

            for (var channel = 0; channel < ChannelCount; channel++)
            {
                var state = _channels[channel];
                if (state.OccupantState == 0)
                {
                    continue;
                }

                state.Occupant = -1;
                state.OccupantState = 0;
                _channels[channel] = state;
            }

            for (var i = 0; i < _nodeCount; i++)
            {
                _nodeLatch[i] = Vector3.zero;
            }
        }

        /// <summary>会话释放：释放缓冲与目标引用；不写目标（Dispose 前的最后一次 flush 已由内核完成）。</summary>
        public override void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            for (var i = 0; i < _nodeCount; i++)
            {
                _nodes[i].Curve = null;
                _nodeLatch[i] = Vector3.zero;
            }

            _nodeCount = 0;
        }

        private static Vector3 Evaluate(in NodePlan plan, float u)
        {
            if (u < 0f)
            {
                u = 0f;
            }
            else if (u > 1f)
            {
                u = 1f;
            }

            var curveValue = plan.Curve != null ? plan.Curve.Evaluate(u) : u;
            return new Vector3(
                plan.From.x + (plan.To.x - plan.From.x) * curveValue,
                plan.From.y + (plan.To.y - plan.From.y) * curveValue,
                plan.From.z + (plan.To.z - plan.From.z) * curveValue);
        }

        private static Vector3 ReadChannel(Transform target, int channel)
        {
            switch (channel)
            {
                case LocalPosition:
                    return target.localPosition;
                case WorldPosition:
                    return target.position;
                case LocalEuler:
                    return target.localEulerAngles;
                case WorldEuler:
                    return target.eulerAngles;
                case LocalScale:
                    return target.localScale;
                default:
                    return Vector3.zero;
            }
        }

        private static void WriteChannel(Transform target, int channel, Vector3 value)
        {
            switch (channel)
            {
                case LocalPosition:
                    target.localPosition = value;
                    break;
                case WorldPosition:
                    target.position = value;
                    break;
                case LocalEuler:
                    target.localEulerAngles = value;
                    break;
                case WorldEuler:
                    target.eulerAngles = value;
                    break;
                case LocalScale:
                    target.localScale = value;
                    break;
                default:
                    // Channel indices are validated at registration; unreachable for valid data.
                    break;
            }
        }
    }
}
