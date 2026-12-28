using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 特效 Prefab 自然时长与时长拉伸倍率的纯计算辅助（运行时 / 编辑器属性面板 / EditMode 测试共用）。
    /// Pure helpers for a VFX prefab's natural duration and stretch rate, shared by runtime, inspector and tests.
    /// </summary>
    /// <remarks>
    /// <para><b>自然时长 D：</b>Prefab 内全部 <see cref="ParticleSystem"/>（含未激活子对象，<c>includeInactive: true</c>）
    /// 各自取 <c>main.duration + max(main.startDelay)</c>，D 为其中最大值；没有粒子系统时 D = 0、数量 = 0
    /// （节点据此报 Warning 并原样实例化）。</para>
    /// <para><b>max(startDelay)：</b><c>ParticleSystem.MainModule.startDelay</c> 是 <see cref="ParticleSystem.MinMaxCurve"/>：
    /// Constant 取 <c>constant</c>；TwoConstants 取两者较大值；Curve / TwoCurves 在曲线时间范围内采样取最大值并乘
    /// <c>curveMultiplier</c>；负值夹为 0。</para>
    /// </remarks>
    internal static class ActVfxDuration
    {
        private const int CurveSamples = 64;

        /// <summary>
        /// 计算 Prefab 内全部 <see cref="ParticleSystem"/> 的自然时长 D（秒）与粒子系统数量。
        /// 没有粒子系统时返回 0 且 <paramref name="particleSystemCount"/> 为 0；<paramref name="prefab"/> 为 null 时同样为 0。
        /// </summary>
        public static float ComputeNaturalDuration(GameObject prefab, out int particleSystemCount)
        {
            particleSystemCount = 0;
            if (prefab == null)
            {
                return 0f;
            }

            var systems = prefab.GetComponentsInChildren<ParticleSystem>(true);
            particleSystemCount = systems.Length;
            var maximum = 0f;
            for (var i = 0; i < systems.Length; i++)
            {
                var system = systems[i];
                if (system == null)
                {
                    continue;
                }

                var natural = GetParticleNaturalDuration(system);
                if (natural > maximum)
                {
                    maximum = natural;
                }
            }

            return maximum;
        }

        /// <summary>单个粒子系统的自然时长 = <c>main.duration + max(main.startDelay)</c>（秒，非负）。</summary>
        public static float GetParticleNaturalDuration(ParticleSystem system)
        {
            if (system == null)
            {
                return 0f;
            }

            var main = system.main;
            return main.duration + GetMaxStartDelay(main);
        }

        /// <summary>
        /// 取 <see cref="ParticleSystem.MainModule.startDelay"/> 的最大量（按 <c>mode</c> 解释 Constant / TwoConstants /
        /// Curve / TwoCurves）；负值与非有限值按 0 处理。
        /// </summary>
        public static float GetMaxStartDelay(ParticleSystem.MainModule main)
        {
            var delay = main.startDelay;
            float value;
            switch (delay.mode)
            {
                case ParticleSystemCurveMode.Constant:
                    value = delay.constant;
                    break;
                case ParticleSystemCurveMode.TwoConstants:
                    value = Mathf.Max(delay.constantMin, delay.constantMax);
                    break;
                case ParticleSystemCurveMode.Curve:
                    value = MaxCurveValue(delay.curve) * delay.curveMultiplier;
                    break;
                case ParticleSystemCurveMode.TwoCurves:
                    value = Mathf.Max(MaxCurveValue(delay.curveMin), MaxCurveValue(delay.curveMax)) * delay.curveMultiplier;
                    break;
                default:
                    value = 0f;
                    break;
            }

            return value > 0f && !float.IsInfinity(value) ? value : 0f;
        }

        private static float MaxCurveValue(AnimationCurve curve)
        {
            if (curve == null || curve.length <= 0)
            {
                return 0f;
            }

            var maximum = curve.Evaluate(0f);
            if (curve.length == 1)
            {
                return maximum > 0f ? maximum : 0f;
            }

            var end = curve.keys[curve.length - 1].time;
            if (!(end > 0f) || float.IsInfinity(end))
            {
                return maximum > 0f ? maximum : 0f;
            }

            for (var i = 1; i <= CurveSamples; i++)
            {
                var sample = curve.Evaluate(end * i / CurveSamples);
                if (sample > maximum)
                {
                    maximum = sample;
                }
            }

            return maximum > 0f ? maximum : 0f;
        }
    }
}
