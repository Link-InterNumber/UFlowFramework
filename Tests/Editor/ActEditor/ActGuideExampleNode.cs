using System;
using PowerCellStudio.Act;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 指南示例自定义节点：在区间 <c>[start, end)</c> 内把目标 <see cref="Light"/> 的 <c>intensity</c> 从
    /// <see cref="fromIntensity"/> 线性改到 <see cref="toIntensity"/>；结束时按 <see cref="keepOnExit"/> 还原或保持当前值。
    /// 只使用 Act 的公共扩展 API，不改任何节点库/属性面板/注册表代码，重新编译后即出现在「示例」分类并可拖入时间轴。
    /// 真实业务里把 <see cref="Light"/> 换成你自己的目标组件（例如 RoleMotor / 角色属性组件）即可；示例选内置 Light
    /// 是为了能直接放在测试/示例程序集里编译运行，无需新增运行时示例程序集。
    /// Guide example custom node; compiled and exercised by ActGuideExampleNodeTests and shown verbatim in docs/act-editor-guide.md.
    /// </summary>
    [Serializable]
    [ActNode("示例", "灯光强度",
        Description = "自定义节点示例：在区间内把目标 Light.intensity 从 fromIntensity 线性改到 toIntensity；结束时还原或保持。",
        Keywords = "guide, example, light, intensity, 示例, 自定义节点, 灯光, 亮度")]
    public sealed class ActGuideLightNode : ActNode
    {
        /// <summary>区间起点（u=0）的灯光强度。Intensity at the start of the interval.</summary>
        public float fromIntensity = 0f;

        /// <summary>区间终点（u=1）的灯光强度。Intensity at the end of the interval.</summary>
        public float toIntensity = 2f;

        /// <summary>结束时保持当前值（true）或还原进入前的值（false）。Keep the current value on exit instead of restoring.</summary>
        public bool keepOnExit;

        /// <summary>
        /// 校验：起终值必须是有限数值；有目标时目标必须挂 <see cref="Light"/>。
        /// 范围/重叠等通用结构校验由 <see cref="ActValidator"/> 负责，无需重复。
        /// </summary>
        public override void Validate(ActNodeValidationContext context)
        {
            if (!IsFinite(fromIntensity) || !IsFinite(toIntensity))
            {
                context.Error("fromIntensity / toIntensity 必须是有限数值");
            }

            if (context.Target != null && context.Target.GetComponent<Light>() == null)
            {
                context.Error("目标缺少 Light 组件");
            }
        }

        /// <summary>
        /// 为一次播放/预览会话创建独立的运行时状态：编译期解析一次目标组件，运行期不再查找。
        /// 不修改节点数据；校验失败的配置返回惰性运行时并通过上下文报告 Error。
        /// </summary>
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            var light = context.Target == null ? null : context.Target.GetComponent<Light>();
            if (light == null)
            {
                context.Error("目标缺少 Light 组件");
                return new InactiveRuntime();
            }

            return new LightRuntime(light, fromIntensity, toIntensity, keepOnExit, context.Length);
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private sealed class LightRuntime : ActNodeRuntime
        {
            private readonly Light _light;
            private readonly float _from;
            private readonly float _to;
            private readonly bool _keepOnExit;
            private readonly float _length;
            private float _baseline;
            private bool _baselineCaptured;
            private bool _entered;

            public LightRuntime(Light light, float from, float to, bool keepOnExit, float length)
            {
                _light = light;
                _from = from;
                _to = to;
                _keepOnExit = keepOnExit;
                _length = length;
            }

            public override void OnEnter(float localTime)
            {
                // 只在第一次进入时记录会话基准：同一会话内循环/重新进入都回到同一基准，不累积上一轮 Keep 的值。
                if (!_baselineCaptured)
                {
                    _baseline = _light.intensity;
                    _baselineCaptured = true;
                }

                _entered = true;
                _light.intensity = _from;
            }

            public override void OnTick(float localTime, float deltaTime)
            {
                // 热路径：只做算术并写目标字段，不分配、不查组件、不拼字符串。
                var u = _length > 0f ? Mathf.Clamp01(localTime / _length) : 1f;
                _light.intensity = _from + (_to - _from) * u;
            }

            public override void OnExit(float localTime)
            {
                if (_entered && !_keepOnExit)
                {
                    _light.intensity = _baseline;
                }

                _entered = false;
            }

            public override void OnRoundReset()
            {
                // 循环回绕或 Seek 重建前调用：把目标字段恢复到会话基准，Keep 不跨轮累积（与内置 Transform/数值节点一致）。
                if (_baselineCaptured)
                {
                    _light.intensity = _baseline;
                }

                _entered = false;
            }

            public override void Dispose()
            {
                // 无需释放的资源；若节点加载了资源或订阅了事件，在这里成对归还/退订（必须幂等，并忽略迟到回调）。
            }
        }

        private sealed class InactiveRuntime : ActNodeRuntime
        {
        }
    }
}
