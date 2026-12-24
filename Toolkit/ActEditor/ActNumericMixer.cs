using System;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 数值属性的会话级通道合成器：按“通道 = 解析后的组件实例 + 规范字段身份”从会话基准值出发，
    /// 以规范顺序（轨道升序 → start 升序 → id 字典序；即节点注册顺序）依次应用活跃节点与 Keep latch 的
    /// Override / Add / Multiply，并在每次求值结束对每个通道只写一次最终值。热路径无反射、无装箱、无托管分配，
    /// 且只遍历活跃 + Keep latch 节点与上次改动过的通道（不扫描未活跃/未排期节点）。
    /// Session-level numeric channel composer registered as an <see cref="ActPlaybackPass"/>.
    /// </summary>
    /// <remarks>
    /// 生命周期与内核边界配合：
    ///  - <c>OnNodeEnter</c> 把节点按规范顺序插入贡献者集合；
    ///  - 中间边界先对本节点按 u=1 结算并 flush（节点仍活跃），随后 <c>OnExit</c> 才发生；
    ///  - <c>OnExit</c>：Restore 从贡献者集合移除（下次 flush 从组合移除并重算/回基准）；Keep 记录退出时刻的插值作为
    ///    latch（自然退出为终值，中途 Stop 为当前位置的值）并留在贡献者集合中，规范排序位置不变；
    ///  - <c>OnRoundReset</c>：清空贡献者与 latch，之后第一次 flush 把上次改动过的通道写回基准值；
    ///  - <c>Dispose</c> 前内核会先退出活动节点并 flush 一次，因此 Keep 保留当前位置、Restore 归回基准。
    /// 基准值在每个通道首次注册（编译期、会话开始）时读取一次；循环/Seek 不重新读取，故 Keep 不跨轮累积。
    /// </remarks>
    internal sealed class ActNumericMixer : ActPlaybackPass
    {
        /// <summary>诊断计数：对目标字段的实际写入次数（测试用来断言“每个时间点每通道只写一次最终值”）。</summary>
        internal static long DiagnosticTargetWrites;

        private struct NodePlan
        {
            public double From;
            public double To;
            public AnimationCurve Curve;
            public ActNumericBlendMode Blend;
            public ActNumericEndBehavior End;
            public float Start;
            public float Length;
        }

        private struct Channel
        {
            public Component Component;
            public ActNumericFieldAccessor Accessor;
            public double Baseline;
        }

        private Channel[] _channels;
        private NodePlan[] _nodes;
        private int[] _nodeChannel;
        private byte[] _nodeState; // 0 = inactive, 1 = active, 2 = keep-latched
        private double[] _nodeLatch;

        // 贡献者 = 活跃 + Keep latch 节点，按规范槽位（节点注册下标）升序保存；只遍历这里，不扫描未活跃节点。
        private int[] _contributors;
        private int _contributorCount;

        private double[] _work;
        private int[] _stamp;
        private int[] _contributedStamp;
        private int[] _prevTouched;
        private int[] _writeList;
        private int[] _touchedNow;
        private int _prevTouchedCount;
        private int _epoch;

        private int _channelCount;
        private int _nodeCount;
        private bool _disposed;

        public ActNumericMixer(ActPlayback playback)
        {
            if (playback == null)
            {
                throw new ArgumentNullException(nameof(playback));
            }

            var capacity = Math.Max(4, playback.NodeCount);
            _channels = new Channel[capacity];
            _nodes = new NodePlan[capacity];
            _nodeChannel = new int[capacity];
            _nodeState = new byte[capacity];
            _nodeLatch = new double[capacity];
            _contributors = new int[capacity];
            _work = new double[capacity];
            _stamp = new int[capacity];
            _contributedStamp = new int[capacity];
            _prevTouched = new int[capacity];
            _writeList = new int[capacity];
            _touchedNow = new int[capacity];
        }

        /// <summary>编译期注册一个数值节点（按内核规范槽位顺序调用），返回它在合成器中的稳定下标。</summary>
        public int Register(Component component, ActNumericFieldAccessor accessor, double from, double to,
            AnimationCurve curve, ActNumericBlendMode blend, ActNumericEndBehavior end, float start, float length)
        {
            if (component == null)
            {
                throw new ArgumentNullException(nameof(component));
            }

            if (accessor == null)
            {
                throw new ArgumentNullException(nameof(accessor));
            }

            var channel = -1;
            for (var c = 0; c < _channelCount; c++)
            {
                if (ReferenceEquals(_channels[c].Component, component) && ReferenceEquals(_channels[c].Accessor, accessor))
                {
                    channel = c;
                    break;
                }
            }

            if (channel < 0)
            {
                if (_channelCount == _channels.Length)
                {
                    GrowChannels();
                }

                channel = _channelCount++;
                _channels[channel] = new Channel
                {
                    Component = component,
                    Accessor = accessor,
                    Baseline = accessor.Getter(component)
                };
            }

            if (_nodeCount == _nodes.Length)
            {
                GrowNodes();
            }

            var index = _nodeCount++;
            _nodes[index] = new NodePlan
            {
                From = from,
                To = to,
                Curve = curve,
                Blend = blend,
                End = end,
                Start = start,
                Length = length
            };
            _nodeChannel[index] = channel;
            _nodeState[index] = 0;
            _nodeLatch[index] = 0.0;
            return index;
        }

        private void GrowChannels()
        {
            var size = _channels.Length * 2;
            Array.Resize(ref _channels, size);
            Array.Resize(ref _work, size);
            Array.Resize(ref _stamp, size);
            Array.Resize(ref _contributedStamp, size);
            Array.Resize(ref _prevTouched, size);
            Array.Resize(ref _writeList, size);
            Array.Resize(ref _touchedNow, size);
        }

        private void GrowNodes()
        {
            var size = _nodes.Length * 2;
            Array.Resize(ref _nodes, size);
            Array.Resize(ref _nodeChannel, size);
            Array.Resize(ref _nodeState, size);
            Array.Resize(ref _nodeLatch, size);
            Array.Resize(ref _contributors, size);
        }

        /// <summary>节点进入区间：按规范下标升序插入贡献者集合（值在每次 flush 时按当前时间计算）。</summary>
        public void OnNodeEnter(int index)
        {
            if (index < 0 || index >= _nodeCount)
            {
                return;
            }

            _nodeState[index] = 1;

            // 规范化插入：保持贡献者按下标升序；相同下标不会重复进入（已存在则原地保留）。
            var lo = 0;
            var hi = _contributorCount;
            while (lo < hi)
            {
                var mid = (lo + hi) >> 1;
                if (_contributors[mid] < index)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }

            if (lo < _contributorCount && _contributors[lo] == index)
            {
                return;
            }

            if (_contributorCount == _contributors.Length)
            {
                Array.Resize(ref _contributors, _contributors.Length * 2);
            }

            if (lo < _contributorCount)
            {
                Array.Copy(_contributors, lo, _contributors, lo + 1, _contributorCount - lo);
            }

            _contributors[lo] = index;
            _contributorCount++;
        }

        /// <summary>
        /// 节点离开区间（自然到达 end、循环/Seek 静默退出或 Stop）：Restore 从组合移除；Keep 记录当前局部时间的
        /// 插值作为 latch（自然退出为终值，中途 Stop 为当前位置的值），并保持其规范排序位置直到本轮结束。
        /// </summary>
        public void OnNodeExit(int index, float localTime)
        {
            if (index < 0 || index >= _nodeCount)
            {
                return;
            }

            var plan = _nodes[index];
            if (plan.End == ActNumericEndBehavior.Keep)
            {
                var u = plan.Length > 0f ? localTime / plan.Length : 1f;
                _nodeLatch[index] = Evaluate(plan, u);
                _nodeState[index] = 2;
            }
            else
            {
                _nodeState[index] = 0;
                RemoveContributor(index);
            }
        }

        private void RemoveContributor(int index)
        {
            var lo = 0;
            var hi = _contributorCount;
            while (lo < hi)
            {
                var mid = (lo + hi) >> 1;
                if (_contributors[mid] < index)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }

            if (lo >= _contributorCount || _contributors[lo] != index)
            {
                return;
            }

            var move = _contributorCount - lo - 1;
            if (move > 0)
            {
                Array.Copy(_contributors, lo + 1, _contributors, lo, move);
            }

            _contributorCount--;
        }

        /// <summary>
        /// 每次求值结束：只遍历活跃 + Keep latch 贡献者（规范顺序），从基准值出发依次应用 Override / Add / Multiply，
        /// 并只对本次涉及（含上次改动、需要回基准）的通道写回一次最终值。稳态不分配、不扫描未活跃节点。
        /// </summary>
        public override void OnAfterEvaluate(float time)
        {
            if (_disposed || _channelCount == 0)
            {
                return;
            }

            _epoch++;
            if (_epoch == int.MaxValue)
            {
                // 极端长会话：重置 stamp 纪元（不分配）。
                Array.Clear(_stamp, 0, _channelCount);
                Array.Clear(_contributedStamp, 0, _channelCount);
                _epoch = 1;
            }

            var writeCount = 0;

            // 上一次改动过的通道先回到基准参与本次合成；若本次没有贡献者，它们会被写回基准值。
            var prev = _prevTouched;
            for (var i = 0; i < _prevTouchedCount; i++)
            {
                var channel = prev[i];
                _work[channel] = _channels[channel].Baseline;
                _stamp[channel] = _epoch;
                _writeList[writeCount++] = channel;
            }

            var contributedCount = 0;
            var contributors = _contributors;
            var count = _contributorCount;
            for (var i = 0; i < count; i++)
            {
                var node = contributors[i];
                var channel = _nodeChannel[node];
                if (_stamp[channel] != _epoch)
                {
                    _stamp[channel] = _epoch;
                    _work[channel] = _channels[channel].Baseline;
                    _writeList[writeCount++] = channel;
                }

                if (_contributedStamp[channel] != _epoch)
                {
                    _contributedStamp[channel] = _epoch;
                    _touchedNow[contributedCount++] = channel;
                }

                var plan = _nodes[node];
                double value;
                if (_nodeState[node] == 2)
                {
                    value = _nodeLatch[node];
                }
                else
                {
                    var u = plan.Length > 0f ? (time - plan.Start) / plan.Length : 1f;
                    value = Evaluate(plan, u);
                }

                switch (plan.Blend)
                {
                    case ActNumericBlendMode.Override:
                        _work[channel] = value;
                        break;
                    case ActNumericBlendMode.Add:
                        _work[channel] += value;
                        break;
                    case ActNumericBlendMode.Multiply:
                        _work[channel] *= value;
                        break;
                    default:
                        // 校验会拒绝非法枚举；运行期防御性按 Override 处理。
                        _work[channel] = value;
                        break;
                }
            }

            for (var i = 0; i < writeCount; i++)
            {
                var channel = _writeList[i];
                _channels[channel].Accessor.Setter(_channels[channel].Component, _work[channel]);
                DiagnosticTargetWrites++;
            }

            // 只有本次确实收到贡献的通道需要在下一次 flush 时回基准；已回基准的通道不再重复写。
            var swap = _prevTouched;
            _prevTouched = _touchedNow;
            _touchedNow = swap;
            _prevTouchedCount = contributedCount;
        }

        /// <summary>循环回绕或 Seek 重建前：清空活跃与 Keep latch；下一次 flush 把上次改动过的通道写回会话基准。</summary>
        public override void OnRoundReset()
        {
            for (var i = 0; i < _contributorCount; i++)
            {
                var node = _contributors[i];
                _nodeState[node] = 0;
                _nodeLatch[node] = 0.0;
            }

            _contributorCount = 0;
        }

        /// <summary>会话释放：清空缓冲与目标引用；不写目标（Dispose 前的最后一次 flush 已由内核完成）。</summary>
        public override void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            for (var c = 0; c < _channelCount; c++)
            {
                _channels[c].Component = null;
                _channels[c].Accessor = null;
            }

            for (var i = 0; i < _nodeCount; i++)
            {
                _nodes[i].Curve = null;
            }

            _channelCount = 0;
            _nodeCount = 0;
            _contributorCount = 0;
            _prevTouchedCount = 0;
        }

        private static double Evaluate(in NodePlan plan, float u)
        {
            if (u < 0f)
            {
                u = 0f;
            }
            else if (u > 1f)
            {
                u = 1f;
            }

            var curveValue = plan.Curve != null ? (double)plan.Curve.Evaluate(u) : u;
            return plan.From + (plan.To - plan.From) * curveValue;
        }
    }
}
