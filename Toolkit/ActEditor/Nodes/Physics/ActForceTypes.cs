using System.Globalization;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 施力时机（3D 与 2D 受力节点共用）：
    /// <see cref="Continuous"/> = 节点活动区间 <c>[start, end)</c> 内每个物理步持续施力；
    /// <see cref="Instant"/> = 进入后的第一个物理步一次性施加冲量 / 速度变化，之后到离开区间不再施加。
    /// When force is applied: continuously on every fixed step while active, or once on the first fixed step after entering.
    /// </summary>
    public enum ActForceApplyMode
    {
        /// <summary>区间内每个物理步施加持续力 / 加速度（对应 3D Force、Acceleration；2D Force、Acceleration）。</summary>
        Continuous = 0,

        /// <summary>进入后的第一个物理步施加一次冲量 / 速度变化（对应 3D Impulse、VelocityChange；2D Impulse、VelocityChange）。</summary>
        Instant = 1
    }

    /// <summary>
    /// 「Rigidbody2D 受力」节点的受力模式。Unity 的 <see cref="ForceMode2D"/> 只有 Force / Impulse 两种，
    /// 本枚举额外表达与 3D 一一对应的 Acceleration / VelocityChange，并在运行时按固定等价关系换算到 2D API：
    /// <list type="bullet">
    /// <item><description><see cref="Force"/>：<c>AddForce(force, ForceMode2D.Force)</c>，持续力，加速度 = force / mass。</description></item>
    /// <item><description><see cref="Acceleration"/>：<c>AddForce(force * mass, ForceMode2D.Force)</c>，等价于 3D <c>ForceMode.Acceleration</c>；加速度 = force，与质量无关。</description></item>
    /// <item><description><see cref="Impulse"/>：<c>AddForce(force, ForceMode2D.Impulse)</c>，一次性冲量，速度变化 = force / mass。</description></item>
    /// <item><description><see cref="VelocityChange"/>：<c>AddForce(force * mass, ForceMode2D.Impulse)</c>（等价于 <c>linearVelocity += force</c>），一次性速度变化 = force，与质量无关。</description></item>
    /// </list>
    /// 启用作用点时上述力都改用 <c>AddForceAtPosition(force2D, point, mode)</c> 的对应换算重载。
    /// 2D force modes with explicit mass-scaling equivalence for Acceleration / VelocityChange.
    /// </summary>
    public enum ActForceMode2D
    {
        /// <summary>持续力：ForceMode2D.Force，加速度 = force / mass。</summary>
        Force = 0,

        /// <summary>持续加速度：以 ForceMode2D.Force 施加 force × mass，加速度 = force（与质量无关）。</summary>
        Acceleration = 1,

        /// <summary>一次性冲量：ForceMode2D.Impulse，速度变化 = force / mass。</summary>
        Impulse = 2,

        /// <summary>一次性速度变化：以 ForceMode2D.Impulse 施加 force × mass，速度变化 = force（与质量无关）。</summary>
        VelocityChange = 3
    }

    /// <summary>
    /// 受力节点共用的只读字段判定与格式化：向量有限性、零向量（3D 全零 / 2D 只看 X、Y）与枚举组合合法性。
    /// 纯函数、无分配对象（格式化仅在报错/诊断字符串中使用）。Read-only force field helpers shared by both nodes.
    /// </summary>
    internal static class ActForceRules
    {
        /// <summary>向量三个分量是否都为有限数（非 NaN、非 ±Infinity）。Whether all three components are finite.</summary>
        public static bool IsFinite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
                   !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
                   !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }

        /// <summary>3D 受力是否为零向量（X、Y、Z 全为 0）。Whether the 3D force is the zero vector.</summary>
        public static bool IsZero3D(Vector3 value)
        {
            return value.x == 0f && value.y == 0f && value.z == 0f;
        }

        /// <summary>2D 受力是否无效果（忽略 Z，仅看 X、Y 是否都为 0）。Whether the 2D force has no effect (X and Y both zero).</summary>
        public static bool IsZero2D(Vector3 value)
        {
            return value.x == 0f && value.y == 0f;
        }

        /// <summary>3D ForceMode 是否属于持续模式（Force / Acceleration）。Whether the mode is a continuous 3D force mode.</summary>
        public static bool IsContinuous3D(ForceMode forceMode)
        {
            return forceMode == ForceMode.Force || forceMode == ForceMode.Acceleration;
        }

        /// <summary>3D ForceMode 是否属于瞬时模式（Impulse / VelocityChange）。Whether the mode is a one-shot 3D force mode.</summary>
        public static bool IsInstant3D(ForceMode forceMode)
        {
            return forceMode == ForceMode.Impulse || forceMode == ForceMode.VelocityChange;
        }

        /// <summary>2D 受力模式是否属于持续模式（Force / Acceleration）。Whether the mode is a continuous 2D force mode.</summary>
        public static bool IsContinuous2D(ActForceMode2D forceMode)
        {
            return forceMode == ActForceMode2D.Force || forceMode == ActForceMode2D.Acceleration;
        }

        /// <summary>2D 受力模式是否属于瞬时模式（Impulse / VelocityChange）。Whether the mode is a one-shot 2D force mode.</summary>
        public static bool IsInstant2D(ActForceMode2D forceMode)
        {
            return forceMode == ActForceMode2D.Impulse || forceMode == ActForceMode2D.VelocityChange;
        }

        /// <summary>以固定区域格式格式化向量，供校验与诊断消息使用（不参与热路径）。Formats a vector for messages.</summary>
        public static string Describe(Vector3 value)
        {
            return "(" + value.x.ToString("0.###", CultureInfo.InvariantCulture) + ", " +
                   value.y.ToString("0.###", CultureInfo.InvariantCulture) + ", " +
                   value.z.ToString("0.###", CultureInfo.InvariantCulture) + ")";
        }
    }
}
