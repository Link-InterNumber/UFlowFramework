using System;
using System.Globalization;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 「物理 / Rigidbody 受力」内置节点（3D）：对 ActRunner 所在目标上的 <see cref="Rigidbody"/> 施力。
    /// Built-in 3D rigidbody force node; see spec §4 / §6 and ticket 09.
    /// </summary>
    /// <remarks>
    /// <para><b>字段：</b><see cref="mode"/>（Continuous / Instant）、<see cref="force"/>（世界方向，不随目标旋转）、
    /// <see cref="forceMode"/>（Force / Acceleration / Impulse / VelocityChange）、<see cref="usePoint"/> 与
    /// <see cref="point"/>（世界坐标作用点）。<see cref="usePoint"/> 为 false 时只调用 <c>AddForce(force, mode)</c>，
    /// 绝不使用带位置重载；为 true 时调用 <c>AddForceAtPosition(force, point, mode)</c>（可产生力矩）。</para>
    /// <para><b>持续 / 瞬时：</b>Continuous 只允许 <see cref="ForceMode.Force"/> / <see cref="ForceMode.Acceleration"/>，
    /// 在节点活动区间 <c>[start, end)</c> 内的每个固定物理步施加；Instant 只允许 <see cref="ForceMode.Impulse"/> /
    /// <see cref="ForceMode.VelocityChange"/>，在进入区间后的<strong>第一个物理步</strong>施加恰好一次（不在
    /// <c>OnEnter</c> 里直接改速度，也不是每个物理步都加），之后到离开区间不再施加。非法 mode × forceMode 组合校验 Error。</para>
    /// <para><b>与主时间轴解耦：</b>主 <see cref="ActRunner.Tick"/> 只推进 <c>CurrentTime</c> 与活动区间；施力发生在 Unity
    /// <c>FixedUpdate</c>（<see cref="ActRunner"/> 的固定步钩子）或等价的 <see cref="ActPlayback.PhysicsStep"/>，读取内核
    /// 当前活跃集。进入发生在两个 FixedUpdate 之间时，下一个物理步即施加；离开区间、暂停、Stop 后不再施力；<c>Seek</c>
    /// 静默重建不补发一次性冲量；Loop 每轮由 <see cref="ActNodeRuntime.OnRoundReset"/> 清空“已施加”状态、下一轮进入时
    /// 重新施加一次。<c>timeScale</c> 由 Unity 物理步数决定，节点不伪造物理步、不按 <c>fixedDeltaTime</c> 自算速度。</para>
    /// <para><b>EditMode 门控：</b>仅 <c>Application.isPlaying</c> 时真正调用 <c>AddForce</c>；EditMode 下仍参与校验与
    /// 物理步调度但绝不施力（节点标 <c>PlayModeOnly = true</c>，时间轴/属性面板/节点库显示「需 Play 模式预览」）。</para>
    /// <para><b>运行时零分配：</b>物理步只读编译期捕获的字段并调用 Unity API，不分配托管内存。</para>
    /// </remarks>
    [Serializable]
    [System.CLSCompliant(false)]
    [ActNode("物理", "Rigidbody 受力",
        Description = "3D 刚体受力：Continuous（区间内每个物理步 AddForce/AddForceAtPosition，Force 或 Acceleration）或 Instant（进入后第一个物理步一次性施加 Impulse 或 VelocityChange，不在 Enter 中直接改速度）；force 为世界方向，usePoint 启用时 point 为世界坐标并使用带位置重载（产生力矩）；离开区间/暂停/停止即停，Seek 不补发，Loop 每轮重新施加一次；只校验并标「需 Play 模式预览」，仅 Play 模式执行。",
        Keywords = "physics, force, rigidbody, addforce, addforceatposition, impulse, acceleration, velocitychange, torque, 物理, 受力, 力, 冲量, 加速度, 速度变化, 刚体, 3D, 力矩, 作用点",
        PlayModeOnly = true)]
    public sealed class ActRigidbodyForceNode : ActNode
    {
        // 诊断计数（internal，仅测试与证据断言用；热路径只做整数递增，不分配）。
        internal static long DiagnosticFixedStepCalls;
        internal static long DiagnosticEditModeSkips;
        internal static long DiagnosticContinuousApplications;
        internal static long DiagnosticInstantApplications;
        internal static long DiagnosticCenterApplications;
        internal static long DiagnosticPointApplications;

        internal static void ResetDiagnostics()
        {
            DiagnosticFixedStepCalls = 0;
            DiagnosticEditModeSkips = 0;
            DiagnosticContinuousApplications = 0;
            DiagnosticInstantApplications = 0;
            DiagnosticCenterApplications = 0;
            DiagnosticPointApplications = 0;
        }

        /// <summary>施力时机：Continuous（每个物理步持续施力）或 Instant（进入后第一个物理步一次性施加）。默认 Continuous。</summary>
        public ActForceApplyMode mode = ActForceApplyMode.Continuous;

        /// <summary>3D 世界方向受力向量（不随目标旋转；按 forceMode 解释为力 N 或冲量 N·s）。默认零向量（校验 Warning）。</summary>
        public Vector3 force = Vector3.zero;

        /// <summary>受力模式：Continuous 用 Force / Acceleration；Instant 用 Impulse / VelocityChange。默认 Force。</summary>
        public ForceMode forceMode = ForceMode.Force;

        /// <summary>是否启用世界坐标作用点；false 时只用 <c>AddForce</c>（绝不调用带位置重载）。默认 false。</summary>
        public bool usePoint;

        /// <summary>世界坐标作用点（仅在 <see cref="usePoint"/> 为 true 时生效，且必须为有限数值）。默认原点。</summary>
        public Vector3 point = Vector3.zero;

        /// <summary>
        /// 校验：非法 mode / forceMode 枚举 → Error；mode × forceMode 非法组合 → Error；force 非有限 → Error、零向量 → Warning；
        /// usePoint 启用时 point 非有限 → Error（关闭时不检查 point）；有目标时缺 Rigidbody → Error、Rigidbody 被禁用 → Error。
        /// 只读、不修改节点或目标。Validates all structural constraints and target component binding.
        /// </summary>
        public override void Validate(ActNodeValidationContext context)
        {
            if (context == null)
            {
                return;
            }

            var modeValid = mode == ActForceApplyMode.Continuous || mode == ActForceApplyMode.Instant;
            var forceModeValid = ActForceRules.IsContinuous3D(forceMode) || ActForceRules.IsInstant3D(forceMode);
            if (!modeValid)
            {
                context.Error("mode 非法：当前值 " + ((int)mode).ToString(CultureInfo.InvariantCulture) +
                              "（应为 Continuous / Instant）");
            }

            if (!forceModeValid)
            {
                context.Error("forceMode 非法：当前值 " + ((int)forceMode).ToString(CultureInfo.InvariantCulture) +
                              "（应为 Force / Acceleration / Impulse / VelocityChange）");
            }

            if (modeValid && forceModeValid && mode == ActForceApplyMode.Continuous && !ActForceRules.IsContinuous3D(forceMode))
            {
                context.Error("mode × forceMode 组合非法：Continuous 只支持 Force / Acceleration，当前 forceMode=" + forceMode +
                              "；请改用 Instant 或调整 forceMode");
            }
            else if (modeValid && forceModeValid && mode == ActForceApplyMode.Instant && !ActForceRules.IsInstant3D(forceMode))
            {
                context.Error("mode × forceMode 组合非法：Instant 只支持 Impulse / VelocityChange，当前 forceMode=" + forceMode +
                              "；请改用 Continuous 或调整 forceMode");
            }

            if (!ActForceRules.IsFinite(force))
            {
                context.Error("force 含非法数值（NaN/Infinity）：" + ActForceRules.Describe(force) + "；仅允许有限数值");
            }
            else if (ActForceRules.IsZero3D(force))
            {
                context.Warning("force 为零向量：不会产生任何施力效果（可忽略或填写非零受力）");
            }

            if (usePoint && !ActForceRules.IsFinite(point))
            {
                context.Error("point 含非法数值（NaN/Infinity）：" + ActForceRules.Describe(point) +
                              "；usePoint 已启用时 point 必须为有限的世界坐标");
            }

            if (context.Target != null)
            {
                var body = context.Target.GetComponent<Rigidbody>();
                if (body == null)
                {
                    context.Error("目标缺少 Rigidbody 组件（3D 受力节点作用于 Runner 所在 GameObject）：请在目标上添加并启用 Rigidbody");
                }
                else if (body.isKinematic)
                {
                    context.Error("目标上的 Rigidbody 已禁用施力（isKinematic=true，运动学刚体）：AddForce 不会改变其速度；请改用动态刚体（isKinematic=false）或移除受力节点");
                }
            }
        }

        /// <summary>
        /// 为一次播放会话创建独立的受力运行时：再次做防御性校验（非法组合/数值/缺组件 → Error 并返回惰性运行时），
        /// 捕获目标 <see cref="Rigidbody"/> 与只读字段快照；不在 Enter 中施加冲量。不修改节点数据。
        /// Creates per-session force state; re-checks structural constraints defensively without mutating the node.
        /// </summary>
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            if (context == null)
            {
                return new InactiveRuntime();
            }

            // 仅 EditMode 确定性预览：只校验、不捕获刚体、不施力。真实施力只发生在 Play 模式预览与运行时。
            if (context.IsEditModePreview)
            {
                return new InactiveRuntime();
            }

            if (context.Target == null)
            {
                context.Error("没有目标 GameObject（无法施加 3D 刚体受力）");
                return new InactiveRuntime();
            }

            var node = context.Node as ActRigidbodyForceNode;
            if (node == null)
            {
                context.Error("没有受力节点数据（ActRigidbodyForceNode）");
                return new InactiveRuntime();
            }

            var mode = node.mode;
            var forceMode = node.forceMode;
            var modeValid = mode == ActForceApplyMode.Continuous || mode == ActForceApplyMode.Instant;
            var forceModeValid = ActForceRules.IsContinuous3D(forceMode) || ActForceRules.IsInstant3D(forceMode);
            if (!modeValid)
            {
                context.Error("mode 非法：当前值 " + ((int)mode).ToString(CultureInfo.InvariantCulture) +
                              "（应为 Continuous / Instant）");
                return new InactiveRuntime();
            }

            if (!forceModeValid)
            {
                context.Error("forceMode 非法：当前值 " + ((int)forceMode).ToString(CultureInfo.InvariantCulture) +
                              "（应为 Force / Acceleration / Impulse / VelocityChange）");
                return new InactiveRuntime();
            }

            if (mode == ActForceApplyMode.Continuous && !ActForceRules.IsContinuous3D(forceMode))
            {
                context.Error("mode × forceMode 组合非法：Continuous 只支持 Force / Acceleration，当前 forceMode=" + forceMode +
                              "；请改用 Instant 或调整 forceMode");
                return new InactiveRuntime();
            }

            if (mode == ActForceApplyMode.Instant && !ActForceRules.IsInstant3D(forceMode))
            {
                context.Error("mode × forceMode 组合非法：Instant 只支持 Impulse / VelocityChange，当前 forceMode=" + forceMode +
                              "；请改用 Continuous 或调整 forceMode");
                return new InactiveRuntime();
            }

            if (!ActForceRules.IsFinite(node.force))
            {
                context.Error("force 含非法数值（NaN/Infinity）：" + ActForceRules.Describe(node.force) + "；仅允许有限数值");
                return new InactiveRuntime();
            }

            if (node.usePoint && !ActForceRules.IsFinite(node.point))
            {
                context.Error("point 含非法数值（NaN/Infinity）：" + ActForceRules.Describe(node.point) +
                              "；usePoint 已启用时 point 必须为有限的世界坐标");
                return new InactiveRuntime();
            }

            var body = context.Target.GetComponent<Rigidbody>();
            if (body == null)
            {
                context.Error("目标缺少 Rigidbody 组件（3D 受力节点作用于 Runner 所在 GameObject）：请在目标上添加并启用 Rigidbody");
                return new InactiveRuntime();
            }

            if (body.isKinematic)
            {
                context.Error("目标上的 Rigidbody 已禁用施力（isKinematic=true，运动学刚体）：AddForce 不会改变其速度；请改用动态刚体（isKinematic=false）或移除受力节点");
                return new InactiveRuntime();
            }

            return new ForceRuntime(context.Playback, body, mode, node.force, forceMode, node.usePoint, node.point);
        }

        private sealed class InactiveRuntime : ActNodeRuntime
        {
        }

        /// <summary>
        /// 单个 3D 受力节点的运行时状态：OnEnter 只记录进入（冲量推迟到第一个物理步）；OnFixedStep 在 Playing 时对
        /// Continuous 每个物理步施加一次、对 Instant 仅在首次施加一次；OnExit/OnRoundReset 清空按轮状态；EditMode 下
        /// 只计入诊断跳过、绝不触碰刚体。热路径零托管分配。
        /// </summary>
        private sealed class ForceRuntime : ActNodeRuntime
        {
            private readonly ActPlayback _playback;
            private readonly Rigidbody _body;
            private readonly ActForceApplyMode _mode;
            private readonly Vector3 _force;
            private readonly ForceMode _forceMode;
            private readonly bool _usePoint;
            private readonly Vector3 _point;

            private bool _entered;
            private bool _instantApplied;
            private bool _disposed;

            public ForceRuntime(ActPlayback playback, Rigidbody body, ActForceApplyMode mode, Vector3 force,
                ForceMode forceMode, bool usePoint, Vector3 point)
            {
                _playback = playback;
                _body = body;
                _mode = mode;
                _force = force;
                _forceMode = forceMode;
                _usePoint = usePoint;
                _point = point;
            }

            public override void OnEnter(float localTime)
            {
                if (_disposed)
                {
                    return;
                }

                _entered = true;
                // Seek 静默重建进入区间时标记为“已施加”，不补发一次性进入冲量；正常进入 / 循环新一轮则等第一个物理步。
                _instantApplied = _playback != null && _playback.IsSeeking;
            }

            public override void OnExit(float localTime)
            {
                _entered = false;
            }

            public override void OnRoundReset()
            {
                // 循环回绕 / Seek 重建前：清掉“已施加”标记，下一轮进入后第一个物理步重新施加一次。
                _entered = false;
                _instantApplied = false;
            }

            public override void OnFixedStep(float fixedDeltaTime)
            {
                if (_disposed || !_entered)
                {
                    return;
                }

                DiagnosticFixedStepCalls++;
                if (!Application.isPlaying)
                {
                    // EditMode 只校验与调度，不施力、不触碰刚体。
                    DiagnosticEditModeSkips++;
                    return;
                }

                if (_mode == ActForceApplyMode.Continuous)
                {
                    Apply();
                    DiagnosticContinuousApplications++;
                    return;
                }

                if (_instantApplied)
                {
                    return;
                }

                _instantApplied = true;
                Apply();
                DiagnosticInstantApplications++;
            }

            private void Apply()
            {
                var body = _body;
                if (body == null)
                {
                    throw new InvalidOperationException("目标上的 Rigidbody 已不存在（可能在播放中被销毁），无法继续施加 3D 受力");
                }

                if (_usePoint)
                {
                    body.AddForceAtPosition(_force, _point, _forceMode);
                    DiagnosticPointApplications++;
                }
                else
                {
                    body.AddForce(_force, _forceMode);
                    DiagnosticCenterApplications++;
                }
            }

            public override void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _entered = false;
                _instantApplied = false;
            }
        }
    }
}
