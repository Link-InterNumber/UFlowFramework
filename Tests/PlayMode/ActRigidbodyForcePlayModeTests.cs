using System;
using System.Collections;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEngine;
using UnityEngine.TestTools;

namespace PowerCellStudio.Tests.PlayMode
{
    /// <summary>
    /// 09「物理 / Rigidbody 受力」3D 节点 PlayMode 真实物理实测（真实 Unity Rigidbody + FixedUpdate，非模拟）：
    ///  - Continuous + Force：每个物理步施力一次，速度 = (force/mass)·t、位移 ≈ ½·(force/mass)·t²，方向沿 force；
    ///  - Continuous + Acceleration：与质量无关（对照 Force 与质量成反比）；
    ///  - Instant + Impulse / VelocityChange：不在 OnEnter 施力，进入后的第一个物理步恰好一次（即使进入发生在两个
    ///    FixedUpdate 之间 / 非零开始时间），之后速度保持不变、不再重复；
    ///  - 离开区间 / Pause / Stop / 自然播完：不再施力（速度不再增长、诊断计数不再增加）；停止 / Seek 不补发瞬时冲量；
    ///  - Loop：每轮进入只施加一次 Instant；Stop 后不再有后续轮次；
    ///  - 可选作用点：usePoint=true 走 AddForceAtPosition 产生力矩/角速度（且对质心线性加速度不变），usePoint=false
    ///    即使 point 有值也绝不走带位置重载（无角速度、诊断计数为中心重载）。
    /// </summary>
    public class ActRigidbodyForcePlayModeTests : PlayModePhysicsTestBase
    {
        protected override string EvidenceFileName => "09-physics-3d-playmode.txt";

        // ---------------------------------------------------------------- Continuous + Force

        [UnityTest]
        public IEnumerator Continuous_Force_AppliesEachFixedStep_VelocityAndDisplacementMatchForceOverMassTimesTime()
        {
            const float mass = 2f;
            var force = new Vector3(10f, 0f, 0f); // a = 5 m/s²
            var target = New3DTarget("Act09_3D_ContinuousForce", mass);
            var asset = NewAsset(Force3D("cont-force", 0f, 30f, ActForceApplyMode.Continuous, ForceMode.Force, force));

            PlayAndEnterAtZero(target, asset);
            var body = target.Body3D;
            Assert.That(Time.inFixedTimeStep, Is.False, "进入发生在 FixedUpdate 之外（Update 阶段的测试协程中）。");
            Assert.That(target.Runner.CurrentTime, Is.Zero);
            Assert.That(target.Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(body.linearVelocity, Is.EqualTo(Vector3.zero), "OnEnter 不直接改速度；施力只能发生在物理步。");
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.Zero);

            var dt = Time.fixedDeltaTime;
            var steps = 12;
            var start = body.position;
            yield return WaitFixedSteps(steps);

            var velocity = body.linearVelocity;
            var displacement = body.position - start;
            var elapsed = steps * dt;
            var acceleration = force.x / mass; // 5
            var expectedV = acceleration * elapsed; // 1.2
            var expectedS = 0.5f * acceleration * elapsed * elapsed; // 0.144
            // 半隐式欧拉（Unity 内部积分）= v0·t + ½·a·t² + ½·a·dt·t
            var expectedSemiImplicit = expectedS + 0.5f * acceleration * dt * elapsed;

            Assert.That(velocity.x, Is.EqualTo(expectedV).Within(0.06f),
                "v = (force/mass)·t：实测 " + F(velocity.x) + " 期望 " + F(expectedV));
            Assert.That(Mathf.Abs(velocity.y), Is.LessThan(1e-3f), "速度方向仅沿 force (+X)。");
            Assert.That(Mathf.Abs(velocity.z), Is.LessThan(1e-3f));
            Assert.That(displacement.x, Is.GreaterThan(0f), "位移沿 force 方向增加。");
            Assert.That(displacement.x, Is.EqualTo(expectedS).Within(expectedS * 0.15f),
                "位移量级 ≈ ½·(F/m)·t²：实测 " + F(displacement.x) + " 期望 " + F(expectedS));
            Assert.That(displacement.x, Is.EqualTo(expectedSemiImplicit).Within(expectedSemiImplicit * 0.06f),
                "位移与半隐式欧拉积分 ½·a·t²+½·a·dt·t 一致：实测 " + F(displacement.x) + " 期望 " + F(expectedSemiImplicit));
            Assert.That(Mathf.Abs(displacement.y), Is.LessThan(1e-3f));
            Assert.That(Mathf.Abs(displacement.z), Is.LessThan(1e-3f));
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.EqualTo(steps),
                "每个固定物理步恰好施加一次 AddForce（12 步 → 12 次）。");
            Assert.That(ActRigidbodyForceNode.DiagnosticCenterApplications, Is.EqualTo(steps));
            Assert.That(ActRigidbodyForceNode.DiagnosticPointApplications, Is.Zero);
            Assert.That(target.Runner.CurrentTime, Is.LessThan(1f), "主时间轴只按帧时长推进，与物理步解耦。");

            AppendEvidence(
                "== " + nameof(Continuous_Force_AppliesEachFixedStep_VelocityAndDisplacementMatchForceOverMassTimesTime) + " ==\n" +
                "节点：Continuous + ForceMode.Force；mass=" + F(mass) + " kg，force=" + V(force) + " N → a = force/mass = " + F(acceleration) + " m/s²；dt=" + F(dt, 5) + " s\n" +
                "固定物理步数=" + steps + "，施力时长 t=" + F(elapsed, 5) + " s；OnEnter 后（物理步前）速度=" + V(Vector3.zero) + "，实际施力次数=" + steps + "\n" +
                "实测速度 v=" + V(velocity) + "；期望 (force/mass)·t=" + V(new Vector3(expectedV, 0f, 0f)) + "；|Δv| 偏差=" + F(Mathf.Abs(velocity.x - expectedV)) + "\n" +
                "实测位移 Δp=" + V(displacement) + "；½·a·t²=" + F(expectedS) + "（比值 " + F(displacement.x / expectedS, 3) + "）；半隐式 ½·a·t²+½·a·dt·t=" + F(expectedSemiImplicit) + "（比值 " + F(displacement.x / expectedSemiImplicit, 3) + "）\n" +
                "结论：速度/位移沿 force 方向增加，速度量级与 (force/mass)×施力时长一致，位移量级与 ½·(force/mass)·t² 一致；每物理步恰好施力一次。");
        }

        [UnityTest]
        public IEnumerator Continuous_Acceleration_IsMassIndependent_WhileForceIsMassDependent()
        {
            var force = new Vector3(10f, 0f, 0f);
            var dt = Time.fixedDeltaTime;
            var steps = 10;
            var elapsed = steps * dt;

            var accelLight = New3DTarget("Act09_3D_AccelLight", 2f, 0f);
            var accelHeavy = New3DTarget("Act09_3D_AccelHeavy", 7f, 25f);
            var forceLight = New3DTarget("Act09_3D_ForceLight", 2f, 50f);
            var forceHeavy = New3DTarget("Act09_3D_ForceHeavy", 7f, 75f);

            var accelAsset = NewAsset(Force3D("accel", 0f, 30f, ActForceApplyMode.Continuous, ForceMode.Acceleration, force));
            var forceAsset = NewAsset(Force3D("force", 0f, 30f, ActForceApplyMode.Continuous, ForceMode.Force, force));

            PlayAndEnterAtZero(accelLight, accelAsset);
            PlayAndEnterAtZero(accelHeavy, accelAsset);
            PlayAndEnterAtZero(forceLight, forceAsset);
            PlayAndEnterAtZero(forceHeavy, forceAsset);
            yield return WaitFixedSteps(steps);

            var vAccelLight = accelLight.Body3D.linearVelocity.x;
            var vAccelHeavy = accelHeavy.Body3D.linearVelocity.x;
            var vForceLight = forceLight.Body3D.linearVelocity.x;
            var vForceHeavy = forceHeavy.Body3D.linearVelocity.x;

            var expectedAccel = force.x * elapsed; // Δv = force·t（与质量无关）= 2.0
            Assert.That(vAccelLight, Is.EqualTo(expectedAccel).Within(0.07f), "Acceleration：Δv = force × t（mass=2）");
            Assert.That(vAccelHeavy, Is.EqualTo(expectedAccel).Within(0.07f), "Acceleration：Δv = force × t（mass=7）");
            Assert.That(Mathf.Abs(vAccelLight - vAccelHeavy), Is.LessThan(0.04f), "Acceleration 必须与质量无关。");

            Assert.That(vForceLight, Is.EqualTo(force.x / 2f * elapsed).Within(0.07f), "对照 Force：mass=2 → Δv=(10/2)·t");
            Assert.That(vForceHeavy, Is.EqualTo(force.x / 7f * elapsed).Within(0.05f), "对照 Force：mass=7 → Δv=(10/7)·t");
            Assert.That(vForceLight / vForceHeavy, Is.EqualTo(3.5f).Within(0.12f), "Force 速度增量与质量成反比（7/2=3.5）。");

            AppendEvidence(
                "== " + nameof(Continuous_Acceleration_IsMassIndependent_WhileForceIsMassDependent) + " ==\n" +
                "force=" + V(force) + "，固定物理步数=" + steps + "，t=" + F(elapsed, 5) + " s；同一会话并发四个真实刚体目标\n" +
                "Acceleration：mass=2 → v=" + F(vAccelLight) + "，mass=7 → v=" + F(vAccelHeavy) + "；期望 force·t=" + F(expectedAccel) + "（与质量无关，相差 " + F(Mathf.Abs(vAccelLight - vAccelHeavy)) + "）\n" +
                "Force 对照：mass=2 → v=" + F(vForceLight) + "（期望 10/2·t=" + F(force.x / 2f * elapsed) + "）；mass=7 → v=" + F(vForceHeavy) + "（期望 10/7·t=" + F(force.x / 7f * elapsed) + "）；比值=" + F(vForceLight / vForceHeavy, 3) + "（期望 3.5）\n" +
                "结论：3D Acceleration 以加速度（force 直接作用）积分，与质量无关；Force 速度增量 = force/mass × t。");
        }

        // ---------------------------------------------------------------- Instant

        [UnityTest]
        public IEnumerator Instant_Impulse_AppliesOnceOnFirstFixedStep_NotInEnter_AndNeverRepeats()
        {
            const float mass = 2f;
            var force = new Vector3(6f, 0f, 0f); // impulse → Δv = 3 m/s
            var target = New3DTarget("Act09_3D_InstantImpulse", mass);
            var asset = NewAsset(Force3D("inst-impulse", 0f, 30f, ActForceApplyMode.Instant, ForceMode.Impulse, force));

            PlayAndEnterAtZero(target, asset);
            var body = target.Body3D;
            Assert.That(Time.inFixedTimeStep, Is.False, "进入发生在两个 FixedUpdate 之间。");
            Assert.That(body.linearVelocity, Is.EqualTo(Vector3.zero), "OnEnter 里不得直接改速度（尚未到物理步）。");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero);

            var dt = Time.fixedDeltaTime;
            yield return WaitFixedSteps(1);
            var v1 = body.linearVelocity;
            var p1 = body.position;
            var expectedJump = force.x / mass; // 3
            Assert.That(v1.x, Is.EqualTo(expectedJump).Within(0.05f),
                "进入后的第一个物理步施加一次 Impulse：Δv = force/mass = 3，实测 " + F(v1.x));
            Assert.That(Mathf.Abs(v1.y), Is.LessThan(1e-3f));
            Assert.That(Mathf.Abs(v1.z), Is.LessThan(1e-3f));
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.EqualTo(1), "恰好施加一次。");
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.Zero);

            var extraSteps = 6;
            yield return WaitFixedSteps(extraSteps);
            var v2 = body.linearVelocity;
            var p2 = body.position;
            var expectedDx = expectedJump * extraSteps * dt; // 3.0 × 0.12 = 0.36（匀速）
            Assert.That(v2.x, Is.EqualTo(v1.x).Within(0.02f), "后续物理步不再加冲量：速度保持 " + F(v1.x));
            Assert.That(Mathf.Abs(v2.y), Is.LessThan(1e-3f));
            Assert.That(Mathf.Abs(v2.z), Is.LessThan(1e-3f));
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.EqualTo(1), "6 个后续物理步后仍只有 1 次施加。");
            Assert.That(p2.x - p1.x, Is.EqualTo(expectedDx).Within(0.03f),
                "只受一次冲量后做匀速直线运动：Δx = v·Δt = " + F(expectedDx) + "，实测 " + F(p2.x - p1.x));
            Assert.That(Mathf.Abs(p2.y - p1.y), Is.LessThan(1e-3f));
            Assert.That(Mathf.Abs(p2.z - p1.z), Is.LessThan(1e-3f));

            AppendEvidence(
                "== " + nameof(Instant_Impulse_AppliesOnceOnFirstFixedStep_NotInEnter_AndNeverRepeats) + " ==\n" +
                "节点：Instant + ForceMode.Impulse；mass=" + F(mass) + " kg，force=" + V(force) + " N·s → Δv = force/mass = " + F(expectedJump) + " m/s；dt=" + F(dt, 5) + " s\n" +
                "OnEnter 后（进入发生在 Update 阶段、两个 FixedUpdate 之间，Time.inFixedTimeStep=false）速度=" + V(Vector3.zero) + "，即时施加次数=0\n" +
                "第 1 个物理步后：v=" + V(v1) + "（期望 " + V(new Vector3(expectedJump, 0f, 0f)) + "），即时施加次数=1\n" +
                "再 " + extraSteps + " 个物理步后：v=" + V(v2) + "（与第 1 步相同，偏差 " + F(Mathf.Abs(v2.x - v1.x)) + "），即时施加次数仍=1；位移 Δp=" + V(p2 - p1) + "，匀速期望 v·Δt=" + F(expectedDx) + "\n" +
                "结论：不在 Enter 直接改速度；进入后第一个物理步施加一次 Impulse，Δv≈impulse/mass，之后不再重复。");
        }

        [UnityTest]
        public IEnumerator Instant_VelocityChange_IsMassIndependent_AndAppliesOnce()
        {
            var force = new Vector3(4f, 0f, 0f);
            var light = New3DTarget("Act09_3D_VC_Light", 2f, 0f);
            var heavy = New3DTarget("Act09_3D_VC_Heavy", 9f, 25f);
            var asset = NewAsset(Force3D("inst-vel", 0f, 30f, ActForceApplyMode.Instant, ForceMode.VelocityChange, force));

            PlayAndEnterAtZero(light, asset);
            PlayAndEnterAtZero(heavy, asset);
            Assert.That(light.Body3D.linearVelocity, Is.EqualTo(Vector3.zero), "Enter 不直接改速度。");
            Assert.That(heavy.Body3D.linearVelocity, Is.EqualTo(Vector3.zero));
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero);

            yield return WaitFixedSteps(1);
            var vLight = light.Body3D.linearVelocity;
            var vHeavy = heavy.Body3D.linearVelocity;
            Assert.That(vLight.x, Is.EqualTo(force.x).Within(0.05f), "VelocityChange：Δv = force = 4（mass=2）");
            Assert.That(vHeavy.x, Is.EqualTo(force.x).Within(0.05f), "VelocityChange：Δv = force = 4（mass=9，与质量无关）");
            Assert.That(Mathf.Abs(vLight.x - vHeavy.x), Is.LessThan(0.03f), "VelocityChange 一次速度变化与质量无关。");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.EqualTo(2), "两个目标各施加一次。");

            yield return WaitFixedSteps(5);
            Assert.That(light.Body3D.linearVelocity.x, Is.EqualTo(vLight.x).Within(0.02f), "之后不再重复施加。");
            Assert.That(heavy.Body3D.linearVelocity.x, Is.EqualTo(vHeavy.x).Within(0.02f));
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.EqualTo(2), "5 个后续物理步后仍各 1 次。");

            AppendEvidence(
                "== " + nameof(Instant_VelocityChange_IsMassIndependent_AndAppliesOnce) + " ==\n" +
                "节点：Instant + ForceMode.VelocityChange；force=" + V(force) + "（Δv = force，与质量无关）；dt=" + F(Time.fixedDeltaTime, 5) + " s\n" +
                "mass=2 → 第 1 个物理步后 v=" + V(vLight) + "；mass=9 → v=" + V(vHeavy) + "；期望 Δv=(4, 0, 0)\n" +
                "再 5 个物理步后：mass=2 → v=" + V(light.Body3D.linearVelocity) + "，mass=9 → v=" + V(heavy.Body3D.linearVelocity) + "；累计施加次数=" + ActRigidbodyForceNode.DiagnosticInstantApplications + "（期望 2）\n" +
                "结论：VelocityChange 在第一个物理步一次性把 force 直接加到速度上，与质量无关，仅一次。");
        }

        [UnityTest]
        public IEnumerator Instant_WithNonZeroStartTime_EnteredBetweenFixedUpdates_AppliesOnNextFixedStepOnce()
        {
            const float mass = 2f;
            var force = new Vector3(6f, 0f, 0f);
            var target = New3DTarget("Act09_3D_InstantLateStart", mass);
            var asset = NewAsset(Force3D("late-instant", 0.2f, 0.6f, ActForceApplyMode.Instant, ForceMode.Impulse, force));
            var body = target.Body3D;
            var runner = target.Runner;

            PlayAndEnterAtZero(target, asset);
            Assert.That(runner.CurrentTime, Is.Zero);
            Assert.That(body.linearVelocity, Is.EqualTo(Vector3.zero));
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero);

            yield return WaitUntil(() => runner.CurrentTime >= 0.2f, 3f, "主时间轴进入 [0.2, 0.8) 的 Instant 节点");
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero,
                "刚进入区间时（Update 阶段，尚未到下一个 FixedUpdate）还没施加冲量。");
            Assert.That(body.linearVelocity, Is.EqualTo(Vector3.zero), "非零开始时间同样不在 Enter 中改速度。");

            yield return WaitFixedSteps(1);
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.EqualTo(1), "进入后的第一个物理步施加一次。");
            var v = body.linearVelocity;
            Assert.That(v.x, Is.EqualTo(force.x / mass).Within(0.05f), "Δv = force/mass = 3。");

            yield return WaitUntil(() => runner.State == ActRunnerState.Idle, 3f, "节点 [0.2, 0.8) 自然播完");
            yield return WaitFixedSteps(4);
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.EqualTo(1), "整段区间只施加一次；播完后不补发。");
            Assert.That(body.linearVelocity.x, Is.EqualTo(v.x).Within(0.02f), "播完后速度保持（冲量仅一次）。");

            AppendEvidence(
                "== " + nameof(Instant_WithNonZeroStartTime_EnteredBetweenFixedUpdates_AppliesOnNextFixedStepOnce) + " ==\n" +
                "节点：[0.2, 0.8) Instant + Impulse；mass=" + F(mass) + "，force=" + V(force) + " → Δv=3；AutoUpdate=true 由真实 FixedUpdate 驱动\n" +
                "主时间轴刚进入 t≥0.2（Update 阶段）时：即时施加次数=" + 0 + "、v=" + V(Vector3.zero) + "（不在 Enter 中改速度）\n" +
                "下一个 FixedUpdate 后：即时施加次数=1、v=" + V(v) + "\n" + "播完并再等 4 个物理步后：即时施加次数仍=1、v=" + V(body.linearVelocity) + "\n" +
                "结论：非零开始时间进入发生在两个 FixedUpdate 之间时，下一个物理步恰好施加一次。");
        }

        // ---------------------------------------------------------------- 离开区间 / Pause / Stop

        [UnityTest]
        public IEnumerator Continuous_ExitInterval_StopsApplying_NewFixedStepsAddNoVelocity()
        {
            const float mass = 2f;
            var force = new Vector3(10f, 0f, 0f);
            var target = New3DTarget("Act09_3D_ExitInterval", mass);
            var asset = NewAsset(Force3D("exit-cont", 0f, 0.3f, ActForceApplyMode.Continuous, ForceMode.Force, force));
            var runner = target.Runner;
            var body = target.Body3D;

            PlayAndEnterAtZero(target, asset);
            yield return WaitUntil(() => runner.State == ActRunnerState.Idle, 4f, "节点 [0, 0.3) 自然播完");
            var appliedAtExit = ActRigidbodyForceNode.DiagnosticContinuousApplications;
            var vEnd = body.linearVelocity;
            Assert.That(appliedAtExit, Is.GreaterThanOrEqualTo(10), "退出前持续施力了若干物理步（实 " + appliedAtExit + " 次）。");
            Assert.That(vEnd.x, Is.EqualTo(appliedAtExit * (force.x / mass) * Time.fixedDeltaTime).Within(0.06f),
                "退出时速度 = 实际施加次数 × (force/mass)·dt = " + F(appliedAtExit * (force.x / mass) * Time.fixedDeltaTime) + "，实测 " + F(vEnd.x));
            var hooksAtExit = ActRigidbodyForceNode.DiagnosticFixedStepCalls;

            var pEnd = body.position;
            yield return WaitFixedSteps(6);
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.EqualTo(appliedAtExit),
                "离开区间后新物理步不再施力（施力次数不增加）。");
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.EqualTo(hooksAtExit),
                "离开区间后新物理步不再调用该节点的物理步钩子。");
            Assert.That(body.linearVelocity.x, Is.EqualTo(vEnd.x).Within(0.02f),
                "离开区间后速度不再按原加速度增长（保持 " + F(vEnd.x) + "）。");
            var coastDx = body.position.x - pEnd.x;
            Assert.That(coastDx, Is.EqualTo(vEnd.x * 6 * Time.fixedDeltaTime).Within(0.03f), "离开后仅做匀速运动。");

            AppendEvidence(
                "== " + nameof(Continuous_ExitInterval_StopsApplying_NewFixedStepsAddNoVelocity) + " ==\n" +
                "节点：[0, 0.3) Continuous + Force；mass=" + F(mass) + "，force=" + V(force) + " → a=5；自然播完时（State=Idle）实际施力次数=" + appliedAtExit + "\n" +
                "退出时 v=" + V(vEnd) + "（= 施加次数 × a·dt = " + F(appliedAtExit * (force.x / mass) * Time.fixedDeltaTime) + "）\n" +
                "退出后再等 6 个物理步：v=" + V(body.linearVelocity) + "（Δv=" + F(body.linearVelocity.x - vEnd.x) + "），施力次数仍=" + ActRigidbodyForceNode.DiagnosticContinuousApplications + "，物理步钩子调用仍=" + ActRigidbodyForceNode.DiagnosticFixedStepCalls + "，位移=" + F(coastDx) + "（匀速期望 " + F(vEnd.x * 6 * Time.fixedDeltaTime) + "）\n" +
                "结论：离开区间后新物理步不再施力，速度不再按原加速度增长。");
        }

        [UnityTest]
        public IEnumerator Pause_StopsApplying_ResumeContinuesAtSameAcceleration()
        {
            const float mass = 2f;
            var force = new Vector3(10f, 0f, 0f);
            var target = New3DTarget("Act09_3D_Pause", mass);
            var asset = NewAsset(Force3D("pause-cont", 0f, 30f, ActForceApplyMode.Continuous, ForceMode.Force, force));
            var runner = target.Runner;
            var body = target.Body3D;

            PlayAndEnterAtZero(target, asset);
            yield return WaitFixedSteps(6);
            var vBeforePause = body.linearVelocity;
            var appliedBefore = ActRigidbodyForceNode.DiagnosticContinuousApplications;
            Assert.That(vBeforePause.x, Is.EqualTo(6 * (force.x / mass) * Time.fixedDeltaTime).Within(0.06f));
            Assert.That(appliedBefore, Is.EqualTo(6));

            runner.Pause();
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Paused));
            yield return WaitFixedSteps(8);
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.EqualTo(appliedBefore),
                "暂停期间不施力（施力次数不增加）。");
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.EqualTo(appliedBefore),
                "暂停期间 Runner.FixedUpdate 不调用物理步钩子。");
            Assert.That(body.linearVelocity.x, Is.EqualTo(vBeforePause.x).Within(1e-4f),
                "暂停期间速度保持不变：实测 " + F(body.linearVelocity.x) + " 期望 " + F(vBeforePause.x));
            var vDuringPause = body.linearVelocity;
            Assert.That(runner.PhysicsStep(Time.fixedDeltaTime), Is.False, "Paused 下 PhysicsStep 入口被拒绝。");

            runner.Resume();
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing));
            yield return WaitFixedSteps(8);
            var vAfterResume = body.linearVelocity;
            var expectedGrowth = 8 * (force.x / mass) * Time.fixedDeltaTime; // 0.8
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.EqualTo(appliedBefore + 8),
                "恢复后每个物理步继续施力。");
            Assert.That(vAfterResume.x, Is.EqualTo(vBeforePause.x + expectedGrowth).Within(0.06f),
                "恢复后速度继续按原加速度增长：期望 " + F(vBeforePause.x + expectedGrowth) + "，实测 " + F(vAfterResume.x));

            AppendEvidence(
                "== " + nameof(Pause_StopsApplying_ResumeContinuesAtSameAcceleration) + " ==\n" +
                "节点：[0, 30) Continuous + Force；mass=" + F(mass) + "，force=" + V(force) + " → a=5；dt=" + F(Time.fixedDeltaTime, 5) + " s\n" +
                "前 6 个物理步：v=" + V(vBeforePause) + "，施力次数=" + appliedBefore + "\n" +
                "Pause 后等 8 个物理步：v=" + V(vDuringPause) + "，施力次数仍=" + appliedBefore + "（暂停不施力，速度不变）\n" +
                "Resume 后再 8 个物理步：v=" + V(vAfterResume) + "（增长 " + F(vAfterResume.x - vBeforePause.x) + "，期望 8·a·dt=" + F(expectedGrowth) + "），累计施力次数=" + ActRigidbodyForceNode.DiagnosticContinuousApplications + "\n" +
                "结论：Pause 不施力，Resume 后从原状态继续按同一加速度增长。");
        }

        [UnityTest]
        public IEnumerator Stop_MidInterval_StopsImmediately_AndNoLateImpulseIsDelivered()
        {
            const float mass = 2f;
            var force = new Vector3(10f, 0f, 0f);
            var target = New3DTarget("Act09_3D_StopContinuous", mass);
            var asset = NewAsset(Force3D("stop-cont", 0f, 30f, ActForceApplyMode.Continuous, ForceMode.Force, force));
            var runner = target.Runner;
            var body = target.Body3D;

            PlayAndEnterAtZero(target, asset);
            yield return WaitFixedSteps(6);
            var vBeforeStop = body.linearVelocity;
            var appliedBeforeStop = ActRigidbodyForceNode.DiagnosticContinuousApplications;
            Assert.That(appliedBeforeStop, Is.EqualTo(6));

            runner.Stop();
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(runner.CurrentTime, Is.Zero);
            Assert.That(runner.PhysicsStep(Time.fixedDeltaTime), Is.False, "Stop 后手动物理步入口被拒绝。");
            yield return WaitFixedSteps(6);
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.EqualTo(appliedBeforeStop),
                "Stop 后立即停止施力（无残留持续施力）。");
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.EqualTo(appliedBeforeStop),
                "Stop 后 FixedUpdate 不再调用该会话的物理步钩子。");
            Assert.That(body.linearVelocity.x, Is.EqualTo(vBeforeStop.x).Within(1e-4f),
                "Stop 后速度保持 " + F(vBeforeStop.x) + "，不再增长。");
            var vDuringStop = body.linearVelocity;
            var continuousAppsDuringStop = ActRigidbodyForceNode.DiagnosticContinuousApplications;
            var continuousHooksDuringStop = ActRigidbodyForceNode.DiagnosticFixedStepCalls;

            // 瞬时冲量：进入后、第一个物理步之前 Stop → 停止后不补发。
            ActRigidbodyForceNode.ResetDiagnostics();
            var instantForce = new Vector3(6f, 0f, 0f);
            var instantTarget = New3DTarget("Act09_3D_StopInstant", mass, 40f);
            var instantAsset = NewAsset(Force3D("stop-inst", 0f, 30f, ActForceApplyMode.Instant, ForceMode.Impulse, instantForce));
            var instantRunner = instantTarget.Runner;
            var instantBody = instantTarget.Body3D;
            PlayAndEnterAtZero(instantTarget, instantAsset);
            Assert.That(instantBody.linearVelocity, Is.EqualTo(Vector3.zero), "刚进入、尚未到物理步：速度仍为 0。");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero);

            instantRunner.Stop();
            Assert.That(instantRunner.State, Is.EqualTo(ActRunnerState.Idle));
            yield return WaitFixedSteps(8);
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero, "停止后不补发瞬时冲量。");
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.Zero, "停止后不再进入物理步钩子。");
            Assert.That(instantBody.linearVelocity, Is.EqualTo(Vector3.zero), "停止后瞬时冲量不会迟到补发：速度保持 0。");
            var vStoppedInstant = instantBody.linearVelocity;
            var instantAppsAfterStop = ActRigidbodyForceNode.DiagnosticInstantApplications;
            var instantHooksAfterStop = ActRigidbodyForceNode.DiagnosticFixedStepCalls;

            AppendEvidence(
                "== " + nameof(Stop_MidInterval_StopsImmediately_AndNoLateImpulseIsDelivered) + " ==\n" +
                "Continuous：mass=" + F(mass) + "，force=" + V(force) + "，6 个物理步后 v=" + V(vBeforeStop) + "、施力次数=" + appliedBeforeStop + " → Stop()\n" +
                "Stop 后再等 6 个物理步：v=" + V(vDuringStop) + "（Δv=" + F(vDuringStop.x - vBeforeStop.x) + "），施力次数仍=" + continuousAppsDuringStop + "，物理步钩子调用仍=" + continuousHooksDuringStop + "\n" +
                "Instant：节点 [0, 30) Instant + Impulse（Δv=3）；Play+Tick(0) 刚进入、尚未到物理步时 v=" + V(Vector3.zero) + "、即时施加=0 → 立刻 Stop() → 再等 8 个物理步：v=" + V(vStoppedInstant) + "、即时施加=" + instantAppsAfterStop + "、物理步钩子=" + instantHooksAfterStop + "\n" +
                "结论：Stop 立即停止持续施力；停止后不补发瞬时冲量，无残留物理步。");
        }

        [UnityTest]
        public IEnumerator NaturalEnd_NoResidualForce_AndReplayStartsFreshSession()
        {
            const float mass = 2f;
            var force = new Vector3(10f, 0f, 0f);
            var target = New3DTarget("Act09_3D_NaturalEnd", mass);
            var asset = NewAsset(Force3D("natural", 0f, 0.3f, ActForceApplyMode.Continuous, ForceMode.Force, force));
            var runner = target.Runner;
            var body = target.Body3D;
            var completed = 0;
            runner.Completed += _ => completed++;

            PlayAndEnterAtZero(target, asset);
            yield return WaitUntil(() => runner.State == ActRunnerState.Idle, 4f, "节点 [0, 0.3) 自然播完");
            Assert.That(completed, Is.EqualTo(1), "自然播完触发 Completed 一次。");
            var applied1 = ActRigidbodyForceNode.DiagnosticContinuousApplications;
            var vEnd = body.linearVelocity.x;
            var hooksAtEnd = ActRigidbodyForceNode.DiagnosticFixedStepCalls;
            Assert.That(vEnd, Is.GreaterThan(0.5f));
            Assert.That(vEnd, Is.EqualTo(applied1 * (force.x / mass) * Time.fixedDeltaTime).Within(0.06f));

            yield return WaitFixedSteps(6);
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.EqualTo(applied1),
                "自然播完后不残留持续施力（无更多施力）。");
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.EqualTo(hooksAtEnd));
            Assert.That(body.linearVelocity.x, Is.EqualTo(vEnd).Within(1e-4f), "自然结束后速度不再增长。");
            var vAfterEndWait = body.linearVelocity.x;
            var appsAfterEndWait = ActRigidbodyForceNode.DiagnosticContinuousApplications;

            // 同一目标重复 Play：新会话从 0 开始，不继承旧的“已施加”状态/不补发旧会话物理步。
            Assert.That(runner.Play(asset), Is.True, Describe(runner.Problems));
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing));
            runner.Tick(0f);
            var vAtReplay = body.linearVelocity.x;
            Assert.That(vAtReplay, Is.EqualTo(vEnd).Within(1e-4f),
                "Enter 不直接改物理速度；重播从当前物理状态继续（上一会话没有残留持续施力）。");
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.EqualTo(applied1));
            yield return WaitFixedSteps(4);
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.EqualTo(applied1 + 4),
                "重播后新会话每个物理步重新施力一次。");
            var expectedReplay = vAtReplay + 4 * (force.x / mass) * Time.fixedDeltaTime;
            Assert.That(body.linearVelocity.x, Is.EqualTo(expectedReplay).Within(0.06f),
                "重播 4 步后速度 = 原速度 + 4·a·dt：" + F(expectedReplay) + "，实测 " + F(body.linearVelocity.x));
            Assert.That(completed, Is.EqualTo(1), "重播未结束前 Completed 不再次触发。");
            runner.Stop();
            yield return WaitFixedSteps(4);
            Assert.That(ActRigidbodyForceNode.DiagnosticContinuousApplications, Is.EqualTo(applied1 + 4), "重播中途 Stop 后立即停止施力。");
            Assert.That(body.linearVelocity.x, Is.EqualTo(expectedReplay).Within(0.02f));
            var vAfterReplayStop = body.linearVelocity.x;
            var appsAfterReplayStop = ActRigidbodyForceNode.DiagnosticContinuousApplications;

            AppendEvidence(
                "== " + nameof(NaturalEnd_NoResidualForce_AndReplayStartsFreshSession) + " ==\n" +
                "节点：[0, 0.3) Continuous + Force；mass=" + F(mass) + "，force=" + V(force) + "；自然播完（Idle）时 v=" + F(vEnd) + "、施力次数=" + applied1 + "\n" +
                "播完后再等 6 个物理步：v=" + F(vAfterEndWait) + "、施力次数仍=" + appsAfterEndWait + "（无残留施力）\n" +
                "重复 Play()+Tick(0)：v=" + F(vAtReplay) + "（Enter 不改速度，旧会话无残留）→ 4 个物理步后 v=" + F(expectedReplay) + "，累计施力次数=" + (applied1 + 4) + "（新会话 +4）→ Stop 后再等 4 步：v=" + F(vAfterReplayStop) + "，施力次数仍=" + appsAfterReplayStop + "\n" +
                "结论：自然结束 / Stop 后不残留持续施力；重复 Play 创建全新会话并按新会话施力。");
        }

        // ---------------------------------------------------------------- Loop / Seek

        [UnityTest]
        public IEnumerator Loop_InstantImpulse_AppliesExactlyOncePerRound_AndStopHaltsLaterRounds()
        {
            const float mass = 2f;
            var force = new Vector3(6f, 0f, 0f); // +3 m/s per round
            var target = New3DTarget("Act09_3D_LoopInstant", mass);
            // 事件键把一轮时长延长到 0.8 s；Instant 节点只占每轮 [0, 0.12)。
            var asset = NewAsset(
                Force3D("loop-inst", 0f, 0.12f, ActForceApplyMode.Instant, ForceMode.Impulse, force),
                EventKey("round-span", 0f, 0.8f, "round-span"));
            var runner = target.Runner;
            var body = target.Body3D;
            runner.Loop = true;

            PlayAndEnterAtZero(target, asset);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(body.linearVelocity, Is.EqualTo(Vector3.zero), "OnEnter 不直接改速度。");
            yield return WaitFixedSteps(2);
            Assert.That(body.linearVelocity.x, Is.EqualTo(3f).Within(0.06f), "第 1 轮只施加一次冲量：Δv = 6/2 = 3。");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.EqualTo(1), "第 1 轮只施加一次（不是每步都加）。");

            var wraps = 0;
            var lastTime = runner.CurrentTime;
            Func<bool> trackTime = () =>
            {
                var now = runner.CurrentTime;
                if (now < lastTime - 0.05f)
                {
                    wraps++;
                }

                lastTime = now;
                return true;
            };

            // 第 2 轮：等回绕并到轮内节点已退出、下一轮尚未开始的窗口 [0.3, 0.7)。
            yield return WaitUntil(() =>
            {
                trackTime();
                return wraps >= 1 && lastTime >= 0.3f && lastTime < 0.7f;
            }, 8f, "等待第 2 轮中后段（回绕后节点 [0,0.12) 已退出）");
            var vRound2 = body.linearVelocity.x;
            var appsRound2 = ActRigidbodyForceNode.DiagnosticInstantApplications;
            Assert.That(vRound2, Is.EqualTo(6f).Within(0.08f), "第 2 轮进入只再施加一次：累计 Δv=6（第 2 轮中途保持，不再增长）。");
            Assert.That(appsRound2, Is.EqualTo(2), "两轮各施加一次（不是每物理步都加）。");

            // 第 3 轮。
            yield return WaitUntil(() =>
            {
                trackTime();
                return wraps >= 2 && lastTime >= 0.3f && lastTime < 0.7f;
            }, 8f, "等待第 3 轮中后段");
            var vRound3 = body.linearVelocity.x;
            Assert.That(vRound3, Is.EqualTo(9f).Within(0.1f), "第 3 轮再施加一次：累计 Δv=9；每轮只一次。");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.EqualTo(3));

            runner.Stop();
            var vAtStop = body.linearVelocity.x;
            var appsAtStop = ActRigidbodyForceNode.DiagnosticInstantApplications;
            yield return WaitRealSeconds(0.4f); // 若 Loop 仍在运行，足以跨入后续轮次
            yield return WaitFixedSteps(4);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(body.linearVelocity.x, Is.EqualTo(vAtStop).Within(1e-4f),
                "Stop 后不再有后续轮次、不补发冲量：速度保持 " + F(vAtStop));
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.EqualTo(appsAtStop),
                "Stop 后强化次数不再增加。");
            var vAfterStopWait = body.linearVelocity.x;
            var appsAfterStopWait = ActRigidbodyForceNode.DiagnosticInstantApplications;

            AppendEvidence(
                "== " + nameof(Loop_InstantImpulse_AppliesExactlyOncePerRound_AndStopHaltsLaterRounds) + " ==\n" +
                "Loop=true；每轮时长 0.8 s（事件键跨度），Instant 节点 [0, 0.12) + Impulse；mass=" + F(mass) + "，force=" + V(force) + " → 每轮 Δv=3 m/s\n" +
                "第 1 轮（2 个物理步后）：v=" + F(3f) + "，即时施加次数=1\n" +
                "第 2 轮中后段（回绕 1 次、t∈[0.3,0.7)）：v=" + F(vRound2) + "，累计即时施加次数=" + appsRound2 + "\n" +
                "第 3 轮中后段（回绕 2 次）：v=" + F(vRound3) + "，累计即时施加次数=3\n" +
                "Stop 后真实等待 0.4 s + 4 个物理步：v=" + F(vAfterStopWait) + "（Stop 时 " + F(vAtStop) + "），累计即时施加次数=" + appsAfterStopWait + "\n" +
                "结论：Loop 每轮进入只施加一次 Instant；轮内后续物理步不再施加；Stop 后无后续轮次、无补发。");
        }

        [UnityTest]
        public IEnumerator SeekIntoInstantInterval_DoesNotBackfillImpulse_NextLoopRoundAppliesAgain()
        {
            const float mass = 2f;
            var force = new Vector3(6f, 0f, 0f); // Δv = 3
            var target = New3DTarget("Act09_3D_SeekInstant", mass);
            var asset = NewAsset(
                Force3D("seek-inst", 0.4f, 0.3f, ActForceApplyMode.Instant, ForceMode.Impulse, force),
                EventKey("round-span", 0f, 0.9f, "round-span"));
            var runner = target.Runner;
            var body = target.Body3D;
            runner.Loop = true;

            PlayAndEnterAtZero(target, asset);
            yield return WaitFixedSteps(2);
            Assert.That(body.linearVelocity, Is.EqualTo(Vector3.zero), "t<0.4 尚未进入 Instant 区间。");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero);

            Assert.That(runner.Seek(0.5f), Is.True, "Seek 到 Instant 区间内部 [0.4, 0.7)。");
            Assert.That(runner.CurrentTime, Is.EqualTo(0.5f).Within(1e-4f));
            yield return WaitFixedSteps(5);
            Assert.That(body.linearVelocity, Is.EqualTo(Vector3.zero), "Seek 静默重建进入区间后不补发一次性冲量。");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero, "Seek 不补发冲量。");

            // 本轮到 0.9 回绕 → 下一轮正常进入 [0.4, 0.7) 时施加一次。
            var wraps = 0;
            var lastTime = runner.CurrentTime;
            yield return WaitUntil(() =>
            {
                var now = runner.CurrentTime;
                if (now < lastTime - 0.05f)
                {
                    wraps++;
                }

                lastTime = now;
                return wraps >= 1 && lastTime >= 0.45f && lastTime < 0.65f;
            }, 8f, "等待下一轮进入 Instant 区间并经过至少一个物理步");
            var vNextRound = body.linearVelocity.x;
            var appsNextRound = ActRigidbodyForceNode.DiagnosticInstantApplications;
            Assert.That(vNextRound, Is.EqualTo(3f).Within(0.07f), "下一轮正常进入后第一个物理步施加一次：Δv=3。");
            Assert.That(appsNextRound, Is.EqualTo(1), "下一轮只施加一次。");

            yield return WaitUntil(() => runner.CurrentTime >= 0.75f && runner.CurrentTime < 0.9f, 4f, "下一轮 Instant 区间已退出");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.EqualTo(1), "同一轮内后续物理步不再施加。");
            Assert.That(body.linearVelocity.x, Is.EqualTo(vNextRound).Within(0.02f));
            var vAfterRoundExit = body.linearVelocity.x;
            var appsAfterRoundExit = ActRigidbodyForceNode.DiagnosticInstantApplications;
            runner.Stop();

            AppendEvidence(
                "== " + nameof(SeekIntoInstantInterval_DoesNotBackfillImpulse_NextLoopRoundAppliesAgain) + " ==\n" +
                "Loop=true；每轮 0.9 s，Instant 节点 [0.4, 0.7) + Impulse；mass=" + F(mass) + "，force=" + V(force) + " → Δv=3\n" +
                "Play 后 t<0.4：v=" + V(Vector3.zero) + "；Seek(0.5) 进入区间内部 → 等 5 个物理步：v=" + V(Vector3.zero) + "，即时施加次数=" + 0 + "（不补发）\n" +
                "回绕至下一轮并进入 [0.45, 0.65)：v=" + F(vNextRound) + "，累计即时施加次数=" + appsNextRound + "（新一轮正常施加一次）；到轮内 t∈[0.75,0.9)：v=" + F(vAfterRoundExit) + "，累计施加次数仍=" + appsAfterRoundExit + "\n" +
                "结论：Seek 静默重建不补发进入冲量；随后新一轮正常进入时照常每轮施加一次。");
        }

        // ---------------------------------------------------------------- 可选作用点

        [UnityTest]
        public IEnumerator Continuous_UsePoint_AppliesTorque_DisabledIgnoresPointAndUsesCenterOverload()
        {
            const float mass = 2f;
            var force = new Vector3(10f, 0f, 0f);
            var dt = Time.fixedDeltaTime;
            var steps = 10;
            var expectedV = force.x / mass * steps * dt;

            // A：usePoint=true，作用点在质心上方 0.5 m（世界坐标）→ 力矩 r×F 绕 -Z，产生角速度；同时质心线性加速度不变。
            var a = New3DTarget("Act09_3D_PointEnabled", mass, 0f, withSphereCollider: true);
            var centerA = a.Body3D.worldCenterOfMass;
            var pointA = centerA + new Vector3(0f, 0.5f, 0f);
            var torqueA = Vector3.Cross(pointA - centerA, force);
            var assetA = NewAsset(Force3D("point-a", 0f, 30f, ActForceApplyMode.Continuous, ForceMode.Force, force, usePoint: true, point: pointA));
            PlayAndEnterAtZero(a, assetA);
            Assert.That(a.Body3D.angularVelocity, Is.EqualTo(Vector3.zero), "Enter 不施力，尚未产生角速度。");
            yield return WaitFixedSteps(steps);
            var wA = a.Body3D.angularVelocity;
            var vA = a.Body3D.linearVelocity;
            var pointAppsA = ActRigidbodyForceNode.DiagnosticPointApplications;
            var centerAppsA = ActRigidbodyForceNode.DiagnosticCenterApplications;
            Assert.That(Mathf.Abs(wA.z), Is.GreaterThan(0.5f),
                "启用作用点（作用点在质心 +Y 0.5 m、力沿 +X）应产生力矩/角速度：实测 ω=" + V(wA));
            Assert.That(Mathf.Sign(wA.z), Is.EqualTo(Mathf.Sign(torqueA.z)),
                "角速度方向与 r×F 力矩方向一致：r×F=" + V(torqueA) + "，实测 ω=" + V(wA));
            Assert.That(Mathf.Abs(wA.x), Is.LessThan(1e-3f));
            Assert.That(Mathf.Abs(wA.y), Is.LessThan(1e-3f));
            Assert.That(vA.x, Is.EqualTo(expectedV).Within(0.07f), "作用点施力对质心的线性速度增量仍 = force/mass·t = " + F(expectedV));
            Assert.That(pointAppsA, Is.EqualTo(steps), "启用作用点时每个物理步走一次 AddForceAtPosition（10 次）。");
            Assert.That(centerAppsA, Is.Zero, "启用作用点时绝不调用无位置重载 AddForce。");
            a.Runner.Stop(); // 停止 A，避免其持续施力干扰关闭作用点时的诊断计数。

            // B：usePoint=false，但 point 字段仍设成质心上方 0.5 m 的偏移 → 必须忽略 point，只走 AddForce，不产生角速度。
            ActRigidbodyForceNode.ResetDiagnostics();
            var b = New3DTarget("Act09_3D_PointDisabled", mass, 40f, withSphereCollider: true);
            var centerB = b.Body3D.worldCenterOfMass;
            var pointB = centerB + new Vector3(0f, 0.5f, 0f);
            var assetB = NewAsset(Force3D("point-b", 0f, 30f, ActForceApplyMode.Continuous, ForceMode.Force, force, usePoint: false, point: pointB));
            PlayAndEnterAtZero(b, assetB);
            yield return WaitFixedSteps(steps);
            var wB = b.Body3D.angularVelocity;
            var vB = b.Body3D.linearVelocity;
            var pointAppsB = ActRigidbodyForceNode.DiagnosticPointApplications;
            var centerAppsB = ActRigidbodyForceNode.DiagnosticCenterApplications;
            Assert.That(wB.magnitude, Is.LessThan(1e-3f),
                "usePoint=false 时绝不误用带位置重载：即使 point 字段有值也不应有角速度，实测 ω=" + V(wB));
            Assert.That(vB.x, Is.EqualTo(expectedV).Within(0.07f), "关闭作用点时线性加速度同为 force/mass。");
            Assert.That(centerAppsB, Is.EqualTo(steps), "关闭作用点时每个物理步走一次 AddForce（10 次）。");
            Assert.That(pointAppsB, Is.Zero, "关闭作用点时绝不调用 AddForceAtPosition。");
            b.Runner.Stop();

            AppendEvidence(
                "== " + nameof(Continuous_UsePoint_AppliesTorque_DisabledIgnoresPointAndUsesCenterOverload) + " ==\n" +
                "节点：Continuous + Force；mass=" + F(mass) + "，force=" + V(force) + "，SphereCollider r=0.5，dt=" + F(dt, 5) + " s，10 个物理步；作用点 = worldCenterOfMass + (0, 0.5, 0)\n" +
                "A) usePoint=true：r=" + V(pointA - centerA) + "，r×F=" + V(torqueA) + " → 实测 ω=" + V(wA) + "，v=" + V(vA) + "；AddForceAtPosition 次数=" + pointAppsA + "，AddForce 次数=" + centerAppsA + "\n" +
                "B) usePoint=false（point 字段仍填 " + V(pointB) + "，必须被忽略）：实测 ω=" + V(wB) + "（|ω|=" + F(wB.magnitude, 6) + "），v=" + V(vB) + "；AddForce 次数=" + centerAppsB + "，AddForceAtPosition 次数=" + pointAppsB + "\n" +
                "结论：启用作用点用 AddForceAtPosition 产生力矩/角速度且线性加速度不变；关闭作用点绝不使用带位置重载（无角速度、只走 AddForce）。");
        }

        [UnityTest]
        public IEnumerator Instant_ImpulseWithPoint_AddsAngularImpulseOnce_AndLinearImpulseOnce()
        {
            const float mass = 2f;
            var force = new Vector3(2f, 0f, 0f); // Impulse → Δv = 1 m/s；r×J = (0,0,-1) → 角冲量
            var target = New3DTarget("Act09_3D_InstantPoint", mass, 0f, withSphereCollider: true);
            var center = target.Body3D.worldCenterOfMass;
            var point = center + new Vector3(0f, 0.5f, 0f);
            var torqueImpulse = Vector3.Cross(point - center, force);
            var asset = NewAsset(Force3D("inst-point", 0f, 30f, ActForceApplyMode.Instant, ForceMode.Impulse, force, usePoint: true, point: point));
            var body = target.Body3D;

            PlayAndEnterAtZero(target, asset);
            Assert.That(body.linearVelocity, Is.EqualTo(Vector3.zero), "Enter 不施力。");
            Assert.That(body.angularVelocity, Is.EqualTo(Vector3.zero));
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero);

            yield return WaitFixedSteps(1);
            var v1 = body.linearVelocity;
            var w1 = body.angularVelocity;
            var expectedV = force.x / mass; // 1
            Assert.That(v1.x, Is.EqualTo(expectedV).Within(0.04f), "Impulse：Δv = force/mass = 1。");
            Assert.That(Mathf.Abs(w1.z), Is.GreaterThan(1f),
                "带作用点的一次性冲量产生角速度（r×J=" + V(torqueImpulse) + "）：实测 ω=" + V(w1));
            Assert.That(Mathf.Sign(w1.z), Is.EqualTo(Mathf.Sign(torqueImpulse.z)), "角速度方向与 r×J 一致。");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.EqualTo(1), "瞬时施加一次。");
            Assert.That(ActRigidbodyForceNode.DiagnosticPointApplications, Is.EqualTo(1), "走一次 AddForceAtPosition。");
            Assert.That(ActRigidbodyForceNode.DiagnosticCenterApplications, Is.Zero);

            yield return WaitFixedSteps(6);
            Assert.That(body.linearVelocity.x, Is.EqualTo(v1.x).Within(0.02f), "线性冲量只施加一次。");
            Assert.That(body.angularVelocity.z, Is.EqualTo(w1.z).Within(0.02f), "角冲量只施加一次，后续物理步不再加力矩。");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.EqualTo(1));
            Assert.That(ActRigidbodyForceNode.DiagnosticPointApplications, Is.EqualTo(1));

            AppendEvidence(
                "== " + nameof(Instant_ImpulseWithPoint_AddsAngularImpulseOnce_AndLinearImpulseOnce) + " ==\n" +
                "节点：Instant + Impulse + usePoint=true；mass=" + F(mass) + "，force=" + V(force) + "，作用点=质心+(0,0.5,0)，r×F=" + V(torqueImpulse) + "\n" +
                "第 1 个物理步后：v=" + V(v1) + "（期望 Δv=(1,0,0)），ω=" + V(w1) + "（方向与 r×J 一致），施加次数=" + 1 + "、AddForceAtPosition=1\n" +
                "再 6 个物理步后：v=" + V(body.linearVelocity) + "，ω=" + V(body.angularVelocity) + "，累计施加次数仍=" + ActRigidbodyForceNode.DiagnosticInstantApplications + "、AddForceAtPosition 仍=" + ActRigidbodyForceNode.DiagnosticPointApplications + "\n" +
                "结论：带作用点的 Instant Impulse 在第一个物理步一次性施加线性冲量与角冲量，之后不再重复。");
        }

        // ---------------------------------------------------------------- 同一物理步内被 Pause / Stop

        [UnityTest]
        public IEnumerator MidStepPause_ByEarlierActiveNode_BlocksRemainingForceNodeInThatStep_ResumeApplies()
        {
            const float mass = 2f;
            var force = new Vector3(6f, 0f, 0f); // Instant Impulse → Δv = 3
            var target = New3DTarget("Act09_3D_MidStepPause", mass);
            // 规范顺序：轨道 0 的 gate 节点先收到 OnFixedStep，在本步内 Pause Runner；轨道 1 的 Instant 受力节点排在其后。
            var asset = NewAsset(
                new PlayModeFixedStepGateNode { id = "gate-pause", start = 0f, length = 10f, action = 0 },
                Force3D("after-gate", 0f, 10f, ActForceApplyMode.Instant, ForceMode.Impulse, force));
            var runner = target.Runner;
            var body = target.Body3D;

            PlayAndEnterAtZero(target, asset);
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero);
            yield return WaitFixedSteps(1);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Paused), "排在前面的节点在本步内暂停了 Runner。");
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.Zero,
                "本步被暂停后，后面的受力节点不得再收到固定步钩子。");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero,
                "本步被暂停后，后面的 Instant 受力节点本步不得施力。");
            Assert.That(body.linearVelocity, Is.EqualTo(Vector3.zero));

            yield return WaitFixedSteps(5);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Paused));
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero, "暂停期间不补发。");
            Assert.That(body.linearVelocity, Is.EqualTo(Vector3.zero));

            runner.Resume();
            yield return WaitFixedSteps(1);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.EqualTo(1), "Resume 后的下一个物理步正常施加一次。");
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.EqualTo(1));
            Assert.That(body.linearVelocity.x, Is.EqualTo(force.x / mass).Within(0.05f), "Δv = 6/2 = 3。");
            runner.Stop();

            AppendEvidence(
                "== " + nameof(MidStepPause_ByEarlierActiveNode_BlocksRemainingForceNodeInThatStep_ResumeApplies) + " ==\n" +
                "轨道 0：PlayModeFixedStepGateNode（首个物理步内调用 Runner.Pause()）；轨道 1：[0, 10) Instant + Impulse，mass=" + F(mass) + "，force=" + V(force) + " → Δv=3；gate 在规范顺序中排在受力节点之前\n" +
                "第 1 个物理步后：State=" + ActRunnerState.Paused + "，受力节点固定步钩子次数=" + 0 + "、即时施加次数=" + 0 + "、v=" + V(Vector3.zero) + "\n" +
                "再等 5 个物理步（仍 Paused）：即时施加次数仍=0、v=" + V(Vector3.zero) + "\n" +
                "Resume 后 1 个物理步：State=Playing、钩子次数=" + ActRigidbodyForceNode.DiagnosticFixedStepCalls + "、即时施加次数=" + ActRigidbodyForceNode.DiagnosticInstantApplications + "、v=" + V(body.linearVelocity) + "\n" +
                "结论：同一物理步内排在前面的节点暂停 Runner 后，本步剩余受力节点不再施力且暂停期间不补发；Resume 后下一步正常施加。");
        }

        [UnityTest]
        public IEnumerator MidStepStop_ByEarlierActiveNode_BlocksRemainingForceNodeInThatStep_AndNoLateImpulse()
        {
            const float mass = 2f;
            var force = new Vector3(6f, 0f, 0f);
            var target = New3DTarget("Act09_3D_MidStepStop", mass);
            var asset = NewAsset(
                new PlayModeFixedStepGateNode { id = "gate-stop", start = 0f, length = 10f, action = 1 },
                Force3D("after-gate", 0f, 10f, ActForceApplyMode.Instant, ForceMode.Impulse, force));
            var runner = target.Runner;
            var body = target.Body3D;

            PlayAndEnterAtZero(target, asset);
            yield return WaitFixedSteps(1);
            yield return WaitRealSeconds(0.1f);
            yield return WaitFixedSteps(4);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Idle), "排在前面的节点在本步内 Stop 了 Runner。");
            Assert.That(ActRigidbodyForceNode.DiagnosticFixedStepCalls, Is.Zero,
                "本步被 Stop 后，后面的受力节点不得再收到固定步钩子/施力。");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.Zero, "停止后不补发瞬时冲量。");
            Assert.That(body.linearVelocity, Is.EqualTo(Vector3.zero), "速度保持 0。");
            Assert.That(runner.CurrentTime, Is.Zero);

            AppendEvidence(
                "== " + nameof(MidStepStop_ByEarlierActiveNode_BlocksRemainingForceNodeInThatStep_AndNoLateImpulse) + " ==\n" +
                "轨道 0：PlayModeFixedStepGateNode（首个物理步内调用 Runner.Stop()）；轨道 1：[0, 10) Instant + Impulse，mass=" + F(mass) + "，force=" + V(force) + " → Δv=3；gate 在规范顺序中排在受力节点之前\n" +
                "首个物理步内 Stop 后再真实等待 0.1 s + 4 个物理步：State=" + runner.State + "、CurrentTime=" + F(runner.CurrentTime) + "、受力节点固定步钩子次数=" + ActRigidbodyForceNode.DiagnosticFixedStepCalls + "、即时施加次数=" + ActRigidbodyForceNode.DiagnosticInstantApplications + "、v=" + V(body.linearVelocity) + "\n" +
                "结论：同一物理步内排在前面的节点停止 Runner 后，本步剩余受力节点不施力，停止后也不补发瞬时冲量。");
        }
    }

}
