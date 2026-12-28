using System;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>Transform 节点写入的通道。Channel of the target Transform modified by an <see cref="ActTransformNode"/>.</summary>
    public enum ActTransformChannel
    {
        /// <summary>位置：Local → <c>localPosition</c>，World → <c>position</c>。Position.</summary>
        Position = 0,

        /// <summary>欧拉旋转：Local → <c>localEulerAngles</c>，World → <c>eulerAngles</c>；按欧拉角逐分量插值。</summary>
        EulerRotation = 1,

        /// <summary>缩放：仅 Local（<c>localScale</c>）；World Scale 只读，校验为 Error。</summary>
        Scale = 2
    }

    /// <summary>Transform 节点写入时使用的空间。Coordinate space used when writing the target Transform.</summary>
    public enum ActTransformSpace
    {
        /// <summary>本地空间。Local space.</summary>
        Local = 0,

        /// <summary>世界空间。World space.</summary>
        World = 1
    }

    /// <summary>Transform 节点离开区间后的结束行为。End behavior when the interval ends or the session stops.</summary>
    public enum ActTransformEndBehavior
    {
        /// <summary>恢复为会话中首次进入该通道前的原值。Restore the original channel value captured before first entry.</summary>
        Restore = 0,

        /// <summary>保留离开时的当前值（自然结束时即终值）。Keep the value at exit (the terminal value at natural end).</summary>
        Keep = 1
    }

    /// <summary>
    /// 「变换 / Transform」内置节点：在区间 <c>[start, end)</c> 内按归一化曲线把目标 Transform 的 Position、
    /// Euler Rotation 或 Scale 通道从起值插值到终值，结束时 Restore 还原原值或 Keep 保持。
    /// Built-in Transform node; see spec §4/§5 for channel, boundary, Restore/Keep, loop and Seek semantics.
    /// </summary>
    /// <remarks>
    /// <para><b>值：</b>值(u) = from + (to - from) * curve(u)，u = clamp01((t - start) / length)，y 允许过冲；
    /// 进入（u=0）写入该式的结果，到达 end 前先按 u=1 结算终值。Euler Rotation 按 Vector3 逐分量插值
    /// （等价 <c>Mathf.LerpUnclamped</c>），路径由 from/to 的欧拉数值决定（例如 350→370 走 +20°，350→10 经过 180°），
    /// 不承诺四元数球面最短路径。Transform 不做时长拉伸：length 只决定 u 的映射，Runner.Speed 只缩放播放时间。</para>
    /// <para><b>通道：</b>每个（空间, 通道）是一个独立属性通道：Local/World Position、Local/World Euler Rotation、Local Scale。
    /// 同空间同通道的节点活动区间（半开 <c>[start, end)</c>）不允许重叠（校验 Error，端点相邻允许）；
    /// 不同通道或不同空间可以并行（写入顺序固定为 Local Position → World Position → Local Euler → World Euler → Local Scale）。
    /// World + Scale 不可直接写（<c>lossyScale</c> 只读），校验为 Error 并拒绝播放，绝不悄悄写 localScale。</para>
    /// <para><b>结束行为：</b>Restore 把通道恢复到“会话开始后首次进入该通道前”捕获的当前值（每通道每会话捕获一次，
    /// 在第一次进入时才读取，不因 Seek/循环重建而重读）；Keep 保留离开时的当前值（自然结束时先结算 u=1 即为终值）。
    /// 会话中途 Stop：Restore 回基准，Keep 保留当前位置。Loop 每轮回到该基准（Keep 不跨轮、不累积）；
    /// Seek 静默重建，结果与从 0 正向推进到同一时刻一致。热路径无反射、无装箱、无托管分配。</para>
    /// </remarks>
    [Serializable]
    [System.CLSCompliant(false)]
    [ActNode("变换", "Transform",
        Description = "在区间内按归一化曲线把目标 Transform 的 Position / Euler Rotation / Scale 从起值插到终值，支持 Local/World 与 Restore/Keep；World 空间不支持 Scale（校验 Error），旋转按欧拉角逐分量插值。",
        Keywords = "transform, position, rotation, euler, scale, move, 变换, 位移, 位置, 旋转, 缩放, 曲线, 插值")]
    public sealed class ActTransformNode : ActNode
    {
        /// <summary>曲线关键帧 x 的校验容差。Tolerance for curve key x bounds.</summary>
        internal const float CurveTimeTolerance = 1e-4f;

        /// <summary>World + Scale 的统一中文错误说明（校验与运行时编译共用）。Unsupported World Scale message.</summary>
        internal const string WorldScaleUnsupportedMessage =
            "世界空间不支持写入 Scale（lossyScale 只读）：请改用 Local 空间或数值属性节点";

        /// <summary>通道：Position / EulerRotation / Scale；默认 Position。Channel to animate.</summary>
        public ActTransformChannel channel = ActTransformChannel.Position;

        /// <summary>空间：Local / World；默认 Local。World + Scale 不支持（校验 Error）。Space.</summary>
        public ActTransformSpace space = ActTransformSpace.Local;

        /// <summary>起值（u=0 的基准向量）；默认零向量（默认零→零为常量；按需设置起终值）。Start value.</summary>
        public Vector3 fromValue = Vector3.zero;

        /// <summary>终值（u=1 的终向量）；默认零向量。End value.</summary>
        public Vector3 toValue = Vector3.zero;

        /// <summary>
        /// 归一化曲线（默认线性两点 (0,0)→(1,1)）；x 限 0..1，y 允许过冲。
        /// 值 = from + (to - from) * curve(u)，u = clamp01((t - start) / length)。
        /// </summary>
        public AnimationCurve curve = AnimationCurve.Linear(0f, 0f, 1f, 1f);

        /// <summary>结束行为：Restore 恢复原值、Keep 保留当前/终值。End behavior.</summary>
        public ActTransformEndBehavior endBehavior = ActTransformEndBehavior.Restore;

        /// <summary>
        /// 校验：枚举合法、World Scale 不支持、曲线（非空、至少一帧、x∈[0,1] 严格递增、y 有限、允许过冲）、
        /// 起终值各分量有限；无目标时不报目标相关错误（Transform 总是存在）。所有问题带 nodeId 与轨道/节点定位。
        /// </summary>
        public override void Validate(ActNodeValidationContext context)
        {
            var channelValid = channel == ActTransformChannel.Position || channel == ActTransformChannel.EulerRotation ||
                               channel == ActTransformChannel.Scale;
            var spaceValid = space == ActTransformSpace.Local || space == ActTransformSpace.World;

            if (!channelValid)
            {
                context.Error("通道无效（应为 Position / Euler Rotation / Scale）");
            }

            if (!spaceValid)
            {
                context.Error("空间无效（应为 Local / World）");
            }

            if (channelValid && spaceValid && channel == ActTransformChannel.Scale && space == ActTransformSpace.World)
            {
                context.Error(WorldScaleUnsupportedMessage);
            }

            if (endBehavior != ActTransformEndBehavior.Restore && endBehavior != ActTransformEndBehavior.Keep)
            {
                context.Error("结束行为无效（应为 Restore / Keep）");
            }

            if (curve == null)
            {
                context.Error("曲线不能为空");
            }
            else
            {
                ValidateCurve(context, curve);
            }

            if (!IsFinite(fromValue))
            {
                context.Error("起值必须为有限数值（Vector3 各分量不得为 NaN 或无穷）");
            }

            if (!IsFinite(toValue))
            {
                context.Error("终值必须为有限数值（Vector3 各分量不得为 NaN 或无穷）");
            }
        }

        private static void ValidateCurve(ActNodeValidationContext context, AnimationCurve value)
        {
            if (value.length == 0)
            {
                context.Error("曲线至少需要一个关键帧");
                return;
            }

            var keys = value.keys;
            for (var i = 0; i < keys.Length; i++)
            {
                var key = keys[i];
                if (float.IsNaN(key.time) || float.IsInfinity(key.time) || key.time < -CurveTimeTolerance ||
                    key.time > 1f + CurveTimeTolerance)
                {
                    context.Error("曲线关键帧的 x 必须位于 0..1：" + key.time.ToString("0.###"));
                    return;
                }

                if (i > 0 && !(key.time > keys[i - 1].time))
                {
                    context.Error("曲线关键帧的 x 必须严格递增（第 " + (i + 1) + " 个关键帧 x=" +
                                  key.time.ToString("0.###") + "）");
                    return;
                }

                if (float.IsNaN(key.value) || float.IsInfinity(key.value))
                {
                    context.Error("曲线关键帧的 y 必须为有限数值（第 " + (i + 1) + " 个关键帧）");
                    return;
                }
            }
        }

        private static bool IsFinite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
                   !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
                   !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }

        /// <summary>
        /// 为一次会话创建独立的 Transform 运行时：解析一次通道与目标 Transform，注册到会话级
        /// <see cref="ActTransformChannels"/> 通道；不修改节点数据，热路径不反射、不分配。
        /// </summary>
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            if (context == null)
            {
                return new InactiveRuntime();
            }

            if (context.Target == null)
            {
                context.Error("没有目标 GameObject（无法驱动 Transform）");
                return new InactiveRuntime();
            }

            if (context.Playback == null || context.Node == null)
            {
                context.Error("没有播放会话（无法驱动 Transform）");
                return new InactiveRuntime();
            }

            if (!ActTransformChannels.TryGetChannelIndex(channel, space, out var channelIndex))
            {
                context.Error(channel == ActTransformChannel.Scale && space == ActTransformSpace.World
                    ? WorldScaleUnsupportedMessage
                    : "变换通道无效（" + channel + " / " + space + "）");
                return new InactiveRuntime();
            }

            if (endBehavior != ActTransformEndBehavior.Restore && endBehavior != ActTransformEndBehavior.Keep)
            {
                context.Error("结束行为无效（应为 Restore / Keep）");
                return new InactiveRuntime();
            }

            if (curve == null)
            {
                context.Error("曲线不能为空");
                return new InactiveRuntime();
            }

            if (!IsFinite(fromValue) || !IsFinite(toValue))
            {
                context.Error("起值或终值必须为有限数值");
                return new InactiveRuntime();
            }

            var transform = context.Target.transform;
            if (transform == null)
            {
                context.Error("目标缺少 Transform 组件");
                return new InactiveRuntime();
            }

            var playback = context.Playback;
            var node = context.Node;
            var channels = playback.FindPass<ActTransformChannels>();
            if (channels == null)
            {
                channels = new ActTransformChannels(playback, transform);
                playback.AddPass(channels);
            }

            var index = channels.Register(channelIndex, fromValue, toValue, curve, endBehavior, node.start, node.length);
            return new TransformRuntime(channels, index);
        }

        private sealed class InactiveRuntime : ActNodeRuntime
        {
        }

        private sealed class TransformRuntime : ActNodeRuntime
        {
            private readonly ActTransformChannels _channels;
            private readonly int _index;

            public TransformRuntime(ActTransformChannels channels, int index)
            {
                _channels = channels;
                _index = index;
            }

            public override void OnEnter(float localTime)
            {
                _channels?.OnNodeEnter(_index);
            }

            // 值在每次求值末尾由通道按当前时间统一写入（先按 u=1 结算再退出）；节点自身 OnTick 不直接写目标。
            public override void OnTick(float localTime, float deltaTime) { }

            public override void OnExit(float localTime)
            {
                _channels?.OnNodeExit(_index, localTime);
            }
        }
    }
}
