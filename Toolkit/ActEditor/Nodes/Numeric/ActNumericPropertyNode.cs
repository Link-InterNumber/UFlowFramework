using System;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>数值属性节点对同一通道（组件实例 + 字段）的混合方式。Override 替换、Add 相加、Multiply 相乘。</summary>
    public enum ActNumericBlendMode
    {
        /// <summary>把当前合成值替换为本节点的插值。Replaces the current composed value.</summary>
        Override = 0,

        /// <summary>把本节点的插值加到当前合成值。Adds the node value.</summary>
        Add = 1,

        /// <summary>把当前合成值乘以本节点的插值。Multiplies the current value.</summary>
        Multiply = 2
    }

    /// <summary>数值属性节点离开区间后的结束行为：Restore 还原（从组合移除）或 Keep 保留终值到本轮结束。</summary>
    public enum ActNumericEndBehavior
    {
        /// <summary>退出时把本节点从通道组合中移除并重算（无剩余贡献则回到基准值）。Remove contribution on exit.</summary>
        Restore = 0,

        /// <summary>退出后保留本节点的终值贡献（latch）到本轮结束，排序位置不变。Latch the final value until round end.</summary>
        Keep = 1
    }

    /// <summary>
    /// 「属性 / 数值属性」内置节点：在区间 <c>[start, end)</c> 内把目标上某个 Component 的 float/int/double
    /// 实例字段按归一化曲线从起值插值到终值，并按 Override / Add / Multiply 与其他数值节点混合，结束时还原或保留。
    /// 值 = from + (to - from) * curve(u)，u = clamp01((t - start) / length)；int 通道以 double 计算并在最终写入时
    /// 四舍五入（中点远离零）。字段与访问器在编译期解析一次，热路径无反射、无装箱、无托管分配。
    /// Built-in numeric property node; see spec §4/§5 for blend, Seek, loop and restore/keep semantics.
    /// </summary>
    [Serializable]
    [ActNode("属性", "数值属性",
        Description = "在区间内把一个 float/int/double 字段从起值经归一化曲线插值到终值；支持 Override / Add / Multiply 混合与 Restore / Keep。",
        Keywords = "numeric, property, value, blend, curve, 属性, 数值, 混合, 曲线, 插值, float, int, double")]
    public sealed class ActNumericPropertyNode : ActNode
    {
        private const float CurveTimeTolerance = 1e-4f;

        /// <summary>
        /// 目标组件类型：保存为 <see cref="Type.AssemblyQualifiedName"/>（手填时也接受唯一类型全名）。
        /// Target component type, stored assembly-qualified so it is restorable across assemblies.
        /// </summary>
        public string componentTypeName = string.Empty;

        /// <summary>目标数值字段名；与 <see cref="fieldDeclaringTypeName"/> 一起构成规范字段身份。Numeric field name.</summary>
        public string fieldName = string.Empty;

        /// <summary>字段的声明类型全名（精确定位继承/隐藏字段）；为空时从组件类型沿基类链按字段名解析。Declaring type full name.</summary>
        public string fieldDeclaringTypeName = string.Empty;

        /// <summary>起值（标量以 double 保存）。Start value.</summary>
        public double fromValue = 0.0;

        /// <summary>终值（标量以 double 保存）。End value.</summary>
        public double toValue = 1.0;

        /// <summary>
        /// 归一化曲线（默认线性两点 (0,0)→(1,1)）；x 限制在 0..1，y 允许过冲。值 = from + (to - from) * curve(u)。
        /// Normalized curve; x in 0..1, y may overshoot. Value = from + (to - from) * curve(u).
        /// </summary>
        public AnimationCurve curve = AnimationCurve.Linear(0f, 0f, 1f, 1f);

        /// <summary>混合方式：Override / Add / Multiply。Blend mode on the target channel.</summary>
        public ActNumericBlendMode blendMode = ActNumericBlendMode.Override;

        /// <summary>结束行为：Restore 移除贡献、Keep 保留终值到本轮结束。End behavior.</summary>
        public ActNumericEndBehavior endBehavior = ActNumericEndBehavior.Restore;

        /// <summary>
        /// 校验：组件类型（存在、Component 子类、非抽象）、字段（存在、实例、public 或 [SerializeField]、非 static/只读/const、
        /// float/int/double）、混合/结束枚举、曲线（非空、x 在 0..1 严格递增、y 有限、允许过冲）、起终值有限；
        /// 有目标时检查目标上是否存在该组件。全部问题带 nodeId 与轨道/节点定位。
        /// </summary>
        public override void Validate(ActNodeValidationContext context)
        {
            if (curve == null)
            {
                context.Error("曲线不能为空");
            }
            else
            {
                ValidateCurve(context, curve);
            }

            if (double.IsNaN(fromValue) || double.IsInfinity(fromValue))
            {
                context.Error("起值必须为有限数值");
            }

            if (double.IsNaN(toValue) || double.IsInfinity(toValue))
            {
                context.Error("终值必须为有限数值");
            }

            if (blendMode != ActNumericBlendMode.Override && blendMode != ActNumericBlendMode.Add &&
                blendMode != ActNumericBlendMode.Multiply)
            {
                context.Error("混合方式无效（应为 Override / Add / Multiply）");
            }

            if (endBehavior != ActNumericEndBehavior.Restore && endBehavior != ActNumericEndBehavior.Keep)
            {
                context.Error("结束行为无效（应为 Restore / Keep）");
            }

            if (!ActNumericFieldResolver.TryResolveComponentType(componentTypeName, out var componentType, out var typeError))
            {
                context.Error(typeError);
                return;
            }

            if (!ActNumericFieldResolver.TryResolveField(componentType, fieldName, fieldDeclaringTypeName, out _,
                    out _, out var fieldError))
            {
                context.Error(fieldError);
                return;
            }

            if (context.Target != null && context.Target.GetComponent(componentType) == null)
            {
                context.Error("目标对象缺少组件 " + componentType.Name + "（" + componentType.FullName + "）");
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

        /// <summary>为一次会话创建独立的数值属性运行时；不修改节点数据（字段、访问器、基准只在编译期解析一次）。</summary>
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            if (context == null || context.Playback == null || context.Target == null)
            {
                return new InactiveRuntime();
            }

            if (!ActNumericFieldResolver.TryResolveComponentType(componentTypeName, out var componentType, out var typeError))
            {
                context.Error(typeError);
                return new InactiveRuntime();
            }

            if (!ActNumericFieldResolver.TryResolveField(componentType, fieldName, fieldDeclaringTypeName, out var field,
                    out var kind, out var fieldError))
            {
                context.Error(fieldError);
                return new InactiveRuntime();
            }

            var component = context.Target.GetComponent(componentType);
            if (component == null)
            {
                context.Error("目标对象缺少组件 " + componentType.Name + "（" + componentType.FullName + "）");
                return new InactiveRuntime();
            }

            if (curve == null)
            {
                context.Error("曲线不能为空");
                return new InactiveRuntime();
            }

            if (blendMode != ActNumericBlendMode.Override && blendMode != ActNumericBlendMode.Add &&
                blendMode != ActNumericBlendMode.Multiply)
            {
                context.Error("混合方式无效（应为 Override / Add / Multiply）");
                return new InactiveRuntime();
            }

            if (endBehavior != ActNumericEndBehavior.Restore && endBehavior != ActNumericEndBehavior.Keep)
            {
                context.Error("结束行为无效（应为 Restore / Keep）");
                return new InactiveRuntime();
            }

            if (double.IsNaN(fromValue) || double.IsInfinity(fromValue) || double.IsNaN(toValue) || double.IsInfinity(toValue))
            {
                context.Error("起值或终值必须为有限数值");
                return new InactiveRuntime();
            }

            var accessor = ActNumericFieldAccessor.GetOrCreate(field, kind);
            var playback = context.Playback;
            var mixer = playback.FindPass<ActNumericMixer>();
            if (mixer == null)
            {
                mixer = new ActNumericMixer(playback);
                playback.AddPass(mixer);
            }

            var index = mixer.Register(component, accessor, fromValue, toValue, curve, blendMode, endBehavior,
                context.Node.start, context.Node.length);
            return new NumericRuntime(mixer, index);
        }

        private sealed class InactiveRuntime : ActNodeRuntime
        {
        }

        private sealed class NumericRuntime : ActNodeRuntime
        {
            private readonly ActNumericMixer _mixer;
            private readonly int _index;

            public NumericRuntime(ActNumericMixer mixer, int index)
            {
                _mixer = mixer;
                _index = index;
            }

            public override void OnEnter(float localTime)
            {
                _mixer?.OnNodeEnter(_index);
            }

            // 值在每次求值末尾由通道按时间统一合成并写入；节点自身 OnTick 不写目标字段。
            public override void OnTick(float localTime, float deltaTime) { }

            public override void OnExit(float localTime)
            {
                _mixer?.OnNodeExit(_index, localTime);
            }
        }
    }
}
