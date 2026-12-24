using System;
using System.Collections;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEngine;
using UnityEngine.TestTools;

namespace PowerCellStudio.Tests.PlayMode
{
    /// <summary>
    /// 09「物理 / Rigidbody2D 受力」2D 节点 PlayMode 真实物理实测（真实 Unity Rigidbody2D + FixedUpdate，非模拟）：
    ///  - Continuous + Force：每物理步 AddForce(force, ForceMode2D.Force)，速度 = (force/mass)·t、位移 ≈ ½·(force/mass)·t²；
    ///  - Continuous + Acceleration：等价换算 force×mass 的持续力 → 与质量无关；对照 Force 与质量成反比；
    ///  - Instant + Impulse：不在 OnEnter 施力，进入后第一个物理步恰好一次，Δv = impulse/mass，之后速度保持；
    ///  - Instant + VelocityChange：等价换算 force×mass 的一次性冲量（linearVelocity += force）→ Δv = force、与质量无关；
    ///  - 离开区间 / Pause / Stop / 自然播完：不再施力；停止 / Seek 不补发冲量；Loop 每轮 Instant 只施加一次，Stop 后无后续轮次；
    ///  - 可选作用点：usePoint=true 走 AddForceAtPosition(force2D, point2D, mode) 产生力矩/角速度（线性加速度不变），
    ///    usePoint=false 即使 point 有值也绝不走带位置重载（无角速度、诊断计数为中心重载）。
    /// 注意：Rigidbody2D.angularVelocity 单位为度/秒（Rigidbody 为弧度/秒）；证据中同时给出换算后的 rad/s。
    /// </summary>
    public class ActRigidbody2DForcePlayModeTests : PlayModePhysicsTestBase
    {
        protected override string EvidenceFileName => "09-physics-2d-playmode.txt";

        private static float Cross2D(Vector2 r, Vector2 f)
        {
            return r.x * f.y - r.y * f.x;
        }

        // ---------------------------------------------------------------- Continuous + Force

        [UnityTest]
        public IEnumerator Continuous_Force_AppliesEachFixedStep_VelocityAndDisplacementMatchForceOverMassTimesTime()
        {
            const float mass = 2f;
            var force = new Vector3(10f, 0f, 0f); // a = 5 m/s²
            var target = New2DTarget("Act09_2D_ContinuousForce", mass);
            var asset = NewAsset(Force2D("cont-force", 0f, 30f, ActForceApplyMode.Continuous, ActForceMode2D.Force, force));

            PlayAndEnterAtZero(target, asset);
            var body = target.Body2D;
            Assert.That(Time.inFixedTimeStep, Is.False, "进入发生在 FixedUpdate 之外（Update 阶段的测试协程中）。");
            Assert.That(target.Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(body.linearVelocity, Is.EqualTo(Vector2.zero), "OnEnter 不直接改速度；施力只能发生在物理步。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticContinuousApplications, Is.Zero);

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
            var expectedSemiImplicit = expectedS + 0.5f * acceleration * dt * elapsed;

            Assert.That(velocity.x, Is.EqualTo(expectedV).Within(0.06f),
                "v = (force/mass)·t：实测 " + F(velocity.x) + " 期望 " + F(expectedV));
            Assert.That(Mathf.Abs(velocity.y), Is.LessThan(1e-3f), "速度方向仅沿 force (+X)。");
            Assert.That(displacement.x, Is.GreaterThan(0f), "位移沿 force 方向增加。");
            Assert.That(displacement.x, Is.EqualTo(expectedS).Within(expectedS * 0.15f),
                "位移量级 ≈ ½·(F/m)·t²：实测 " + F(displacement.x) + " 期望 " + F(expectedS));
            Assert.That(displacement.x, Is.EqualTo(expectedSemiImplicit).Within(expectedSemiImplicit * 0.06f),
                "位移与半隐式欧拉积分 ½·a·t²+½·a·dt·t 一致：实测 " + F(displacement.x) + " 期望 " + F(expectedSemiImplicit));
            Assert.That(Mathf.Abs(displacement.y), Is.LessThan(1e-3f));
            Assert.That(ActRigidbody2DForceNode.DiagnosticContinuousApplications, Is.EqualTo(steps),
                "每个固定物理步恰好施加一次 AddForce(ForceMode2D.Force)（12 步 → 12 次）。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticCenterApplications, Is.EqualTo(steps));
            Assert.That(ActRigidbody2DForceNode.DiagnosticPointApplications, Is.Zero);

            AppendEvidence(
                "== " + nameof(Continuous_Force_AppliesEachFixedStep_VelocityAndDisplacementMatchForceOverMassTimesTime) + " ==\n" +
                "节点：Continuous + ActForceMode2D.Force → AddForce(force, ForceMode2D.Force)；mass=" + F(mass) + " kg，force=" + V(force) + " N → a = force/mass = " + F(acceleration) + " m/s²；gravityScale=0、damping=0；dt=" + F(dt, 5) + " s\n" +
                "固定物理步数=" + steps + "，施力时长 t=" + F(elapsed, 5) + " s；OnEnter 后（物理步前）速度=" + V2(Vector2.zero) + "，实际施力次数=" + steps + "\n" +
                "实测速度 v=" + V2(velocity) + "；期望 (force/mass)·t=" + V2(new Vector2(expectedV, 0f)) + "；|Δv| 偏差=" + F(Mathf.Abs(velocity.x - expectedV)) + "\n" +
                "实测位移 Δp=" + V2(displacement) + "；½·a·t²=" + F(expectedS) + "（比值 " + F(displacement.x / expectedS, 3) + "）；半隐式 ½·a·t²+½·a·dt·t=" + F(expectedSemiImplicit) + "（比值 " + F(displacement.x / expectedSemiImplicit, 3) + "）\n" +
                "结论：2D Continuous Force 速度/位移沿 force 方向增加，速度量级与 (force/mass)×施力时长一致、位移量级与 ½·(force/mass)·t² 一致；每物理步恰好施力一次。");
        }

        [UnityTest]
        public IEnumerator Continuous_Acceleration_IsForceTimesMass_MassIndependent_WhileForceIsMassDependent()
        {
            var force = new Vector3(10f, 0f, 0f);
            var dt = Time.fixedDeltaTime;
            var steps = 10;
            var elapsed = steps * dt;

            var accelLight = New2DTarget("Act09_2D_AccelLight", 2f, 0f);
            var accelHeavy = New2DTarget("Act09_2D_AccelHeavy", 6f, 25f);
            var forceLight = New2DTarget("Act09_2D_ForceLight", 2f, 50f);
            var forceHeavy = New2DTarget("Act09_2D_ForceHeavy", 6f, 75f);

            var accelAsset = NewAsset(Force2D("accel", 0f, 30f, ActForceApplyMode.Continuous, ActForceMode2D.Acceleration, force));
            var forceAsset = NewAsset(Force2D("force", 0f, 30f, ActForceApplyMode.Continuous, ActForceMode2D.Force, force));

            PlayAndEnterAtZero(accelLight, accelAsset);
            PlayAndEnterAtZero(accelHeavy, accelAsset);
            PlayAndEnterAtZero(forceLight, forceAsset);
            PlayAndEnterAtZero(forceHeavy, forceAsset);
            yield return WaitFixedSteps(steps);

            var vAccelLight = accelLight.Body2D.linearVelocity.x;
            var vAccelHeavy = accelHeavy.Body2D.linearVelocity.x;
            var vForceLight = forceLight.Body2D.linearVelocity.x;
            var vForceHeavy = forceHeavy.Body2D.linearVelocity.x;

            var expectedAccel = force.x * elapsed; // Δv = force × t（force × mass 的持续力 / mass）→ 与质量无关，2.0
            Assert.That(vAccelLight, Is.EqualTo(expectedAccel).Within(0.07f),
                "Acceleration（等价 force×mass 的 ForceMode2D.Force）：Δv = force×t（mass=2）");
            Assert.That(vAccelHeavy, Is.EqualTo(expectedAccel).Within(0.07f),
                "Acceleration（等价 force×mass 的 ForceMode2D.Force）：Δv = force×t（mass=6）");
            Assert.That(Mathf.Abs(vAccelLight - vAccelHeavy), Is.LessThan(0.04f), "2D Acceleration 换算后必须与质量无关。");

            Assert.That(vForceLight, Is.EqualTo(force.x / 2f * elapsed).Within(0.07f), "对照 Force：mass=2 → Δv=(10/2)·t");
            Assert.That(vForceHeavy, Is.EqualTo(force.x / 6f * elapsed).Within(0.05f), "对照 Force：mass=6 → Δv=(10/6)·t");
            Assert.That(vForceLight / vForceHeavy, Is.EqualTo(3f).Within(0.12f), "对照 Force 速度增量与质量成反比（6/2=3）。");

            AppendEvidence(
                "== " + nameof(Continuous_Acceleration_IsForceTimesMass_MassIndependent_WhileForceIsMassDependent) + " ==\n" +
                "force=" + V(force) + "，固定物理步数=" + steps + "，t=" + F(elapsed, 5) + " s；同一会话并发四个真实 Rigidbody2D 目标（gravityScale=0）\n" +
                "Acceleration（内部 AddForce(force×mass, ForceMode2D.Force)）：mass=2 → v=" + F(vAccelLight) + "，mass=6 → v=" + F(vAccelHeavy) + "；期望 force·t=" + F(expectedAccel) + "（与质量无关，相差 " + F(Mathf.Abs(vAccelLight - vAccelHeavy)) + "）\n" +
                "Force 对照：mass=2 → v=" + F(vForceLight) + "（期望 10/2·t=" + F(force.x / 2f * elapsed) + "）；mass=6 → v=" + F(vForceHeavy) + "（期望 10/6·t=" + F(force.x / 6f * elapsed) + "）；比值=" + F(vForceLight / vForceHeavy, 3) + "（期望 3）\n" +
                "结论：2D Continuous Acceleration 以 force×mass 换算到 ForceMode2D.Force，得到与质量无关的加速度（Δv = force·t）；Force 则 Δv = force/mass·t。");
        }

        // ---------------------------------------------------------------- Instant

        [UnityTest]
        public IEnumerator Instant_Impulse_AppliesOnceOnFirstFixedStep_NotInEnter_AndNeverRepeats()
        {
            const float mass = 4f;
            var force = new Vector3(8f, 0f, 0f); // impulse → Δv = 2 m/s
            var target = New2DTarget("Act09_2D_InstantImpulse", mass);
            var asset = NewAsset(Force2D("inst-impulse", 0f, 30f, ActForceApplyMode.Instant, ActForceMode2D.Impulse, force));

            PlayAndEnterAtZero(target, asset);
            var body = target.Body2D;
            Assert.That(Time.inFixedTimeStep, Is.False, "进入发生在两个 FixedUpdate 之间。");
            Assert.That(body.linearVelocity, Is.EqualTo(Vector2.zero), "OnEnter 里不得直接改速度（尚未到物理步）。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.Zero);

            var dt = Time.fixedDeltaTime;
            yield return WaitFixedSteps(1);
            var v1 = body.linearVelocity;
            var p1 = body.position;
            var expectedJump = force.x / mass; // 2
            Assert.That(v1.x, Is.EqualTo(expectedJump).Within(0.05f),
                "进入后的第一个物理步施加一次 ForceMode2D.Impulse：Δv = force/mass = 2，实测 " + F(v1.x));
            Assert.That(Mathf.Abs(v1.y), Is.LessThan(1e-3f));
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.EqualTo(1), "恰好施加一次。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticContinuousApplications, Is.Zero);

            var extraSteps = 6;
            yield return WaitFixedSteps(extraSteps);
            var v2 = body.linearVelocity;
            var p2 = body.position;
            var expectedDx = expectedJump * extraSteps * dt; // 2.0 × 0.12 = 0.24
            Assert.That(v2.x, Is.EqualTo(v1.x).Within(0.02f), "后续物理步不再加冲量：速度保持 " + F(v1.x));
            Assert.That(Mathf.Abs(v2.y), Is.LessThan(1e-3f));
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.EqualTo(1), "6 个后续物理步后仍只有 1 次施加。");
            Assert.That(p2.x - p1.x, Is.EqualTo(expectedDx).Within(0.03f),
                "只受一次冲量后做匀速直线运动：Δx = v·Δt = " + F(expectedDx) + "，实测 " + F(p2.x - p1.x));
            Assert.That(Mathf.Abs(p2.y - p1.y), Is.LessThan(1e-3f));

            AppendEvidence(
                "== " + nameof(Instant_Impulse_AppliesOnceOnFirstFixedStep_NotInEnter_AndNeverRepeats) + " ==\n" +
                "节点：Instant + ActForceMode2D.Impulse → AddForce(force, ForceMode2D.Impulse)；mass=" + F(mass) + " kg，force=" + V(force) + " N·s → Δv = force/mass = " + F(expectedJump) + " m/s；dt=" + F(dt, 5) + " s\n" +
                "OnEnter 后（进入发生在 Update 阶段、两个 FixedUpdate 之间，Time.inFixedTimeStep=false）速度=" + V2(Vector2.zero) + "，即时施加次数=0\n" +
                "第 1 个物理步后：v=" + V2(v1) + "（期望 " + V2(new Vector2(expectedJump, 0f)) + "），即时施加次数=1\n" +
                "再 " + extraSteps + " 个物理步后：v=" + V2(v2) + "（与第 1 步相同，偏差 " + F(Mathf.Abs(v2.x - v1.x)) + "），即时施加次数仍=1；位移 Δp=" + V2(p2 - p1) + "，匀速期望 v·Δt=" + F(expectedDx) + "\n" +
                "结论：2D Instant Impulse 不在 Enter 直接改速度；进入后第一个物理步施加一次，Δv≈impulse/mass，之后不再重复。");
        }

        [UnityTest]
        public IEnumerator Instant_VelocityChange_IsEquivalentToLinearVelocityPlusEqualsForce_MassIndependent()
        {
            var force = new Vector3(3f, 0f, 0f);
            var light = New2DTarget("Act09_2D_VC_Light", 2f, 0f);
            var heavy = New2DTarget("Act09_2D_VC_Heavy", 6f, 25f);
            var asset = NewAsset(Force2D("inst-vel", 0f, 30f, ActForceApplyMode.Instant, ActForceMode2D.VelocityChange, force));

            PlayAndEnterAtZero(light, asset);
            PlayAndEnterAtZero(heavy, asset);
            Assert.That(light.Body2D.linearVelocity, Is.EqualTo(Vector2.zero), "Enter 不直接改速度。");
            Assert.That(heavy.Body2D.linearVelocity, Is.EqualTo(Vector2.zero));
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.Zero);

            yield return WaitFixedSteps(1);
            var vLight = light.Body2D.linearVelocity;
            var vHeavy = heavy.Body2D.linearVelocity;
            Assert.That(vLight.x, Is.EqualTo(force.x).Within(0.04f), "VelocityChange：Δv = force = 3（mass=2）");
            Assert.That(vHeavy.x, Is.EqualTo(force.x).Within(0.04f), "VelocityChange：Δv = force = 3（mass=6，与质量无关）");
            Assert.That(Mathf.Abs(vLight.x - vHeavy.x), Is.LessThan(0.03f), "VelocityChange 等价于 linearVelocity += force，与质量无关。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.EqualTo(2), "两个目标各施加一次。");

            yield return WaitFixedSteps(5);
            Assert.That(light.Body2D.linearVelocity.x, Is.EqualTo(vLight.x).Within(0.02f), "之后不再重复施加。");
            Assert.That(heavy.Body2D.linearVelocity.x, Is.EqualTo(vHeavy.x).Within(0.02f));
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.EqualTo(2), "5 个后续物理步后仍各 1 次。");

            AppendEvidence(
                "== " + nameof(Instant_VelocityChange_IsEquivalentToLinearVelocityPlusEqualsForce_MassIndependent) + " ==\n" +
                "节点：Instant + ActForceMode2D.VelocityChange（内部 AddForce(force×mass, ForceMode2D.Impulse)，等价 linearVelocity += force）；force=" + V(force) + "（Δv = force，与质量无关）；dt=" + F(Time.fixedDeltaTime, 5) + " s\n" +
                "mass=2 → 第 1 个物理步后 v=" + V2(vLight) + "；mass=6 → v=" + V2(vHeavy) + "；期望 Δv=(3, 0)\n" +
                "再 5 个物理步后：mass=2 → v=" + V2(light.Body2D.linearVelocity) + "，mass=6 → v=" + V2(heavy.Body2D.linearVelocity) + "；累计施加次数=" + ActRigidbody2DForceNode.DiagnosticInstantApplications + "（期望 2）\n" +
                "结论：2D VelocityChange 等价于 linearVelocity += force（force×mass 的一次性冲量），在第一个物理步一次性生效、与质量无关、仅一次。");
        }

        // ---------------------------------------------------------------- 离开区间 / Pause / Stop

        [UnityTest]
        public IEnumerator Continuous_ExitInterval_StopsApplying_NewFixedStepsAddNoVelocity()
        {
            const float mass = 2f;
            var force = new Vector3(10f, 0f, 0f);
            var target = New2DTarget("Act09_2D_ExitInterval", mass);
            var asset = NewAsset(Force2D("exit-cont", 0f, 0.3f, ActForceApplyMode.Continuous, ActForceMode2D.Force, force));
            var runner = target.Runner;
            var body = target.Body2D;

            PlayAndEnterAtZero(target, asset);
            yield return WaitUntil(() => runner.State == ActRunnerState.Idle, 4f, "节点 [0, 0.3) 自然播完");
            var appliedAtExit = ActRigidbody2DForceNode.DiagnosticContinuousApplications;
            var vEnd = body.linearVelocity;
            Assert.That(appliedAtExit, Is.GreaterThanOrEqualTo(10), "退出前持续施力了若干物理步（实 " + appliedAtExit + " 次）。");
            Assert.That(vEnd.x, Is.EqualTo(appliedAtExit * (force.x / mass) * Time.fixedDeltaTime).Within(0.06f),
                "退出时速度 = 实际施加次数 × (force/mass)·dt = " + F(appliedAtExit * (force.x / mass) * Time.fixedDeltaTime) + "，实测 " + F(vEnd.x));
            var hooksAtExit = ActRigidbody2DForceNode.DiagnosticFixedStepCalls;
            var pEnd = body.position;

            yield return WaitFixedSteps(6);
            Assert.That(ActRigidbody2DForceNode.DiagnosticContinuousApplications, Is.EqualTo(appliedAtExit),
                "离开区间后新物理步不再施力（施力次数不增加）。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticFixedStepCalls, Is.EqualTo(hooksAtExit),
                "离开区间后新物理步不再调用该节点的物理步钩子。");
            Assert.That(body.linearVelocity.x, Is.EqualTo(vEnd.x).Within(0.02f),
                "离开区间后速度不再按原加速度增长（保持 " + F(vEnd.x) + "）。");
            var coastDx = body.position.x - pEnd.x;
            Assert.That(coastDx, Is.EqualTo(vEnd.x * 6 * Time.fixedDeltaTime).Within(0.03f), "离开后仅做匀速运动。");

            AppendEvidence(
                "== " + nameof(Continuous_ExitInterval_StopsApplying_NewFixedStepsAddNoVelocity) + " ==\n" +
                "节点：[0, 0.3) Continuous + ActForceMode2D.Force；mass=" + F(mass) + "，force=" + V(force) + " → a=5；自然播完时（State=Idle）实际施力次数=" + appliedAtExit + "\n" +
                "退出时 v=" + V2(vEnd) + "（= 施加次数 × a·dt = " + F(appliedAtExit * (force.x / mass) * Time.fixedDeltaTime) + "）\n" +
                "退出后再等 6 个物理步：v=" + V2(body.linearVelocity) + "（Δv=" + F(body.linearVelocity.x - vEnd.x) + "），施力次数仍=" + ActRigidbody2DForceNode.DiagnosticContinuousApplications + "，物理步钩子调用仍=" + ActRigidbody2DForceNode.DiagnosticFixedStepCalls + "，位移=" + F(coastDx) + "（匀速期望 " + F(vEnd.x * 6 * Time.fixedDeltaTime) + "）\n" +
                "结论：离开区间后新物理步不再施力，速度不再按原加速度增长。");
        }

        [UnityTest]
        public IEnumerator Pause_StopsApplying_ResumeContinuesAtSameAcceleration()
        {
            const float mass = 2f;
            var force = new Vector3(10f, 0f, 0f);
            var target = New2DTarget("Act09_2D_Pause", mass);
            var asset = NewAsset(Force2D("pause-cont", 0f, 30f, ActForceApplyMode.Continuous, ActForceMode2D.Force, force));
            var runner = target.Runner;
            var body = target.Body2D;

            PlayAndEnterAtZero(target, asset);
            yield return WaitFixedSteps(6);
            var vBeforePause = body.linearVelocity;
            var appliedBefore = ActRigidbody2DForceNode.DiagnosticContinuousApplications;
            Assert.That(vBeforePause.x, Is.EqualTo(6 * (force.x / mass) * Time.fixedDeltaTime).Within(0.06f));
            Assert.That(appliedBefore, Is.EqualTo(6));

            runner.Pause();
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Paused));
            yield return WaitFixedSteps(8);
            var vDuringPause = body.linearVelocity;
            Assert.That(ActRigidbody2DForceNode.DiagnosticContinuousApplications, Is.EqualTo(appliedBefore),
                "暂停期间不施力（施力次数不增加）。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticFixedStepCalls, Is.EqualTo(appliedBefore),
                "暂停期间 Runner.FixedUpdate 不调用物理步钩子。");
            Assert.That(vDuringPause.x, Is.EqualTo(vBeforePause.x).Within(1e-4f),
                "暂停期间速度保持不变：实测 " + F(vDuringPause.x) + " 期望 " + F(vBeforePause.x));
            Assert.That(runner.PhysicsStep(Time.fixedDeltaTime), Is.False, "Paused 下 PhysicsStep 入口被拒绝。");

            runner.Resume();
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing));
            yield return WaitFixedSteps(8);
            var vAfterResume = body.linearVelocity;
            var expectedGrowth = 8 * (force.x / mass) * Time.fixedDeltaTime; // 0.8
            Assert.That(ActRigidbody2DForceNode.DiagnosticContinuousApplications, Is.EqualTo(appliedBefore + 8),
                "恢复后每个物理步继续施力。");
            Assert.That(vAfterResume.x, Is.EqualTo(vBeforePause.x + expectedGrowth).Within(0.06f),
                "恢复后速度继续按原加速度增长：期望 " + F(vBeforePause.x + expectedGrowth) + "，实测 " + F(vAfterResume.x));

            AppendEvidence(
                "== " + nameof(Pause_StopsApplying_ResumeContinuesAtSameAcceleration) + " ==\n" +
                "节点：[0, 30) Continuous + ActForceMode2D.Force；mass=" + F(mass) + "，force=" + V(force) + " → a=5；dt=" + F(Time.fixedDeltaTime, 5) + " s\n" +
                "前 6 个物理步：v=" + V2(vBeforePause) + "，施力次数=" + appliedBefore + "\n" +
                "Pause 后等 8 个物理步：v=" + V2(vDuringPause) + "，施力次数仍=" + appliedBefore + "（暂停不施力，速度不变）\n" +
                "Resume 后再 8 个物理步：v=" + V2(vAfterResume) + "（增长 " + F(vAfterResume.x - vBeforePause.x) + "，期望 8·a·dt=" + F(expectedGrowth) + "），累计施力次数=" + ActRigidbody2DForceNode.DiagnosticContinuousApplications + "\n" +
                "结论：2D Pause 不施力，Resume 后从原状态继续按同一加速度增长。");
        }

        [UnityTest]
        public IEnumerator Stop_MidInterval_StopsImmediately_AndNoLateImpulseIsDelivered()
        {
            const float mass = 2f;
            var force = new Vector3(10f, 0f, 0f);
            var target = New2DTarget("Act09_2D_StopContinuous", mass);
            var asset = NewAsset(Force2D("stop-cont", 0f, 30f, ActForceApplyMode.Continuous, ActForceMode2D.Force, force));
            var runner = target.Runner;
            var body = target.Body2D;

            PlayAndEnterAtZero(target, asset);
            yield return WaitFixedSteps(6);
            var vBeforeStop = body.linearVelocity;
            var appliedBeforeStop = ActRigidbody2DForceNode.DiagnosticContinuousApplications;
            Assert.That(appliedBeforeStop, Is.EqualTo(6));

            runner.Stop();
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(runner.CurrentTime, Is.Zero);
            Assert.That(runner.PhysicsStep(Time.fixedDeltaTime), Is.False, "Stop 后手动物理步入口被拒绝。");
            yield return WaitFixedSteps(6);
            var vDuringStop = body.linearVelocity;
            var appsDuringStop = ActRigidbody2DForceNode.DiagnosticContinuousApplications;
            var hooksDuringStop = ActRigidbody2DForceNode.DiagnosticFixedStepCalls;
            Assert.That(appsDuringStop, Is.EqualTo(appliedBeforeStop), "Stop 后立即停止施力（无残留持续施力）。");
            Assert.That(hooksDuringStop, Is.EqualTo(appliedBeforeStop), "Stop 后 FixedUpdate 不再调用该会话的物理步钩子。");
            Assert.That(vDuringStop.x, Is.EqualTo(vBeforeStop.x).Within(1e-4f),
                "Stop 后速度保持 " + F(vBeforeStop.x) + "，不再增长。");

            // 瞬时冲量：进入后、第一个物理步之前 Stop → 停止后不补发。
            ActRigidbody2DForceNode.ResetDiagnostics();
            var instantForce = new Vector3(8f, 0f, 0f);
            var instantTarget = New2DTarget("Act09_2D_StopInstant", mass, 40f);
            var instantAsset = NewAsset(Force2D("stop-inst", 0f, 30f, ActForceApplyMode.Instant, ActForceMode2D.Impulse, instantForce));
            var instantRunner = instantTarget.Runner;
            var instantBody = instantTarget.Body2D;
            PlayAndEnterAtZero(instantTarget, instantAsset);
            Assert.That(instantBody.linearVelocity, Is.EqualTo(Vector2.zero), "刚进入、尚未到物理步：速度仍为 0。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.Zero);

            instantRunner.Stop();
            Assert.That(instantRunner.State, Is.EqualTo(ActRunnerState.Idle));
            yield return WaitFixedSteps(8);
            var vStoppedInstant = instantBody.linearVelocity;
            var instantAppsAfterStop = ActRigidbody2DForceNode.DiagnosticInstantApplications;
            var instantHooksAfterStop = ActRigidbody2DForceNode.DiagnosticFixedStepCalls;
            Assert.That(instantAppsAfterStop, Is.Zero, "停止后不补发瞬时冲量。");
            Assert.That(instantHooksAfterStop, Is.Zero, "停止后不再进入物理步钩子。");
            Assert.That(vStoppedInstant, Is.EqualTo(Vector2.zero), "停止后瞬时冲量不会迟到补发：速度保持 0。");

            AppendEvidence(
                "== " + nameof(Stop_MidInterval_StopsImmediately_AndNoLateImpulseIsDelivered) + " ==\n" +
                "Continuous：mass=" + F(mass) + "，force=" + V(force) + "，6 个物理步后 v=" + V2(vBeforeStop) + "、施力次数=" + appliedBeforeStop + " → Stop()\n" +
                "Stop 后再等 6 个物理步：v=" + V2(vDuringStop) + "（Δv=" + F(vDuringStop.x - vBeforeStop.x) + "），施力次数仍=" + appsDuringStop + "，物理步钩子调用仍=" + hooksDuringStop + "\n" +
                "Instant：节点 [0, 30) Instant + Impulse（Δv=4）；Play+Tick(0) 刚进入、尚未到物理步时 v=" + V2(Vector2.zero) + "、即时施加=0 → 立刻 Stop() → 再等 8 个物理步：v=" + V2(vStoppedInstant) + "、即时施加=" + instantAppsAfterStop + "、物理步钩子=" + instantHooksAfterStop + "\n" +
                "结论：2D Stop 立即停止持续施力；停止后不补发瞬时冲量，无残留物理步。");
        }

        [UnityTest]
        public IEnumerator NaturalEnd_NoResidualForce_AndReplayStartsFreshSession()
        {
            const float mass = 2f;
            var force = new Vector3(10f, 0f, 0f);
            var target = New2DTarget("Act09_2D_NaturalEnd", mass);
            var asset = NewAsset(Force2D("natural", 0f, 0.3f, ActForceApplyMode.Continuous, ActForceMode2D.Force, force));
            var runner = target.Runner;
            var body = target.Body2D;
            var completed = 0;
            runner.Completed += _ => completed++;

            PlayAndEnterAtZero(target, asset);
            yield return WaitUntil(() => runner.State == ActRunnerState.Idle, 4f, "节点 [0, 0.3) 自然播完");
            Assert.That(completed, Is.EqualTo(1), "自然播完触发 Completed 一次。");
            var applied1 = ActRigidbody2DForceNode.DiagnosticContinuousApplications;
            var vEnd = body.linearVelocity.x;
            var hooksAtEnd = ActRigidbody2DForceNode.DiagnosticFixedStepCalls;
            Assert.That(vEnd, Is.GreaterThan(0.5f));
            Assert.That(vEnd, Is.EqualTo(applied1 * (force.x / mass) * Time.fixedDeltaTime).Within(0.06f));

            yield return WaitFixedSteps(6);
            var vAfterEndWait = body.linearVelocity.x;
            var appsAfterEndWait = ActRigidbody2DForceNode.DiagnosticContinuousApplications;
            Assert.That(appsAfterEndWait, Is.EqualTo(applied1), "自然播完后不残留持续施力（无更多施力）。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticFixedStepCalls, Is.EqualTo(hooksAtEnd));
            Assert.That(vAfterEndWait, Is.EqualTo(vEnd).Within(1e-4f), "自然结束后速度不再增长。");

            // 同一目标重复 Play：新会话从 0 开始，不继承旧的“已施加”状态/不补发旧会话物理步。
            Assert.That(runner.Play(asset), Is.True, Describe(runner.Problems));
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing));
            runner.Tick(0f);
            var vAtReplay = body.linearVelocity.x;
            Assert.That(vAtReplay, Is.EqualTo(vEnd).Within(1e-4f),
                "Enter 不直接改物理速度；重播从当前物理状态继续（上一会话没有残留持续施力）。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticContinuousApplications, Is.EqualTo(applied1));
            yield return WaitFixedSteps(4);
            var expectedReplay = vAtReplay + 4 * (force.x / mass) * Time.fixedDeltaTime;
            var appsAfterReplay = ActRigidbody2DForceNode.DiagnosticContinuousApplications;
            Assert.That(appsAfterReplay, Is.EqualTo(applied1 + 4), "重播后新会话每个物理步重新施力一次。");
            Assert.That(body.linearVelocity.x, Is.EqualTo(expectedReplay).Within(0.06f),
                "重播 4 步后速度 = 原速度 + 4·a·dt：" + F(expectedReplay) + "，实测 " + F(body.linearVelocity.x));
            Assert.That(completed, Is.EqualTo(1), "重播未结束前 Completed 不再次触发。");
            runner.Stop();
            yield return WaitFixedSteps(4);
            var vAfterReplayStop = body.linearVelocity.x;
            var appsAfterReplayStop = ActRigidbody2DForceNode.DiagnosticContinuousApplications;
            Assert.That(appsAfterReplayStop, Is.EqualTo(applied1 + 4), "重播中途 Stop 后立即停止施力。");
            Assert.That(vAfterReplayStop, Is.EqualTo(expectedReplay).Within(0.02f));

            AppendEvidence(
                "== " + nameof(NaturalEnd_NoResidualForce_AndReplayStartsFreshSession) + " ==\n" +
                "节点：[0, 0.3) Continuous + ActForceMode2D.Force；mass=" + F(mass) + "，force=" + V(force) + "；自然播完（Idle）时 v=" + F(vEnd) + "、施力次数=" + applied1 + "\n" +
                "播完后再等 6 个物理步：v=" + F(vAfterEndWait) + "、施力次数仍=" + appsAfterEndWait + "（无残留施力）\n" +
                "重复 Play()+Tick(0)：v=" + F(vAtReplay) + "（Enter 不改速度，旧会话无残留）→ 4 个物理步后 v=" + F(expectedReplay) + "，累计施力次数=" + appsAfterReplay + "（新会话 +4）→ Stop 后再等 4 步：v=" + F(vAfterReplayStop) + "，施力次数仍=" + appsAfterReplayStop + "\n" +
                "结论：2D 自然结束 / Stop 后不残留持续施力；重复 Play 创建全新会话并按新会话施力。");
        }

        // ---------------------------------------------------------------- Loop / Seek

        [UnityTest]
        public IEnumerator Loop_InstantImpulse_AppliesExactlyOncePerRound_AndStopHaltsLaterRounds()
        {
            const float mass = 2f;
            var force = new Vector3(6f, 0f, 0f); // +3 m/s per round
            var target = New2DTarget("Act09_2D_LoopInstant", mass);
            var asset = NewAsset(
                Force2D("loop-inst", 0f, 0.12f, ActForceApplyMode.Instant, ActForceMode2D.Impulse, force),
                EventKey("round-span", 0f, 0.8f, "round-span"));
            var runner = target.Runner;
            var body = target.Body2D;
            runner.Loop = true;

            PlayAndEnterAtZero(target, asset);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(body.linearVelocity, Is.EqualTo(Vector2.zero), "OnEnter 不直接改速度。");
            yield return WaitFixedSteps(2);
            Assert.That(body.linearVelocity.x, Is.EqualTo(3f).Within(0.06f), "第 1 轮只施加一次冲量：Δv = 6/2 = 3。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.EqualTo(1), "第 1 轮只施加一次（不是每步都加）。");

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

            yield return WaitUntil(() =>
            {
                trackTime();
                return wraps >= 1 && lastTime >= 0.3f && lastTime < 0.7f;
            }, 8f, "等待第 2 轮中后段（回绕后节点 [0,0.12) 已退出）");
            var vRound2 = body.linearVelocity.x;
            var appsRound2 = ActRigidbody2DForceNode.DiagnosticInstantApplications;
            Assert.That(vRound2, Is.EqualTo(6f).Within(0.08f), "第 2 轮进入只再施加一次：累计 Δv=6（第 2 轮中途保持，不再增长）。");
            Assert.That(appsRound2, Is.EqualTo(2), "两轮各施加一次（不是每物理步都加）。");

            yield return WaitUntil(() =>
            {
                trackTime();
                return wraps >= 2 && lastTime >= 0.3f && lastTime < 0.7f;
            }, 8f, "等待第 3 轮中后段");
            var vRound3 = body.linearVelocity.x;
            Assert.That(vRound3, Is.EqualTo(9f).Within(0.1f), "第 3 轮再施加一次：累计 Δv=9；每轮只一次。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.EqualTo(3));

            runner.Stop();
            var vAtStop = body.linearVelocity.x;
            var appsAtStop = ActRigidbody2DForceNode.DiagnosticInstantApplications;
            yield return WaitRealSeconds(0.4f); // 若 Loop 仍在运行，足以跨入后续轮次
            yield return WaitFixedSteps(4);
            var vAfterStopWait = body.linearVelocity.x;
            var appsAfterStopWait = ActRigidbody2DForceNode.DiagnosticInstantApplications;
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(vAfterStopWait, Is.EqualTo(vAtStop).Within(1e-4f),
                "Stop 后不再有后续轮次、不补发冲量：速度保持 " + F(vAtStop));
            Assert.That(appsAfterStopWait, Is.EqualTo(appsAtStop), "Stop 后强化次数不再增加。");

            AppendEvidence(
                "== " + nameof(Loop_InstantImpulse_AppliesExactlyOncePerRound_AndStopHaltsLaterRounds) + " ==\n" +
                "Loop=true；每轮时长 0.8 s（事件键跨度），Instant 节点 [0, 0.12) + ActForceMode2D.Impulse；mass=" + F(mass) + "，force=" + V(force) + " → 每轮 Δv=3 m/s\n" +
                "第 1 轮（2 个物理步后）：v=" + F(3f) + "，即时施加次数=1\n" +
                "第 2 轮中后段（回绕 1 次、t∈[0.3,0.7)）：v=" + F(vRound2) + "，累计即时施加次数=" + appsRound2 + "\n" +
                "第 3 轮中后段（回绕 2 次）：v=" + F(vRound3) + "，累计即时施加次数=3\n" +
                "Stop 后真实等待 0.4 s + 4 个物理步：v=" + F(vAfterStopWait) + "（Stop 时 " + F(vAtStop) + "），累计即时施加次数=" + appsAfterStopWait + "\n" +
                "结论：2D Loop 每轮进入只施加一次 Instant；轮内后续物理步不再施加；Stop 后无后续轮次、无补发。");
        }

        [UnityTest]
        public IEnumerator SeekIntoInstantInterval_DoesNotBackfillImpulse_NextLoopRoundAppliesAgain()
        {
            const float mass = 2f;
            var force = new Vector3(6f, 0f, 0f); // Δv = 3
            var target = New2DTarget("Act09_2D_SeekInstant", mass);
            var asset = NewAsset(
                Force2D("seek-inst", 0.4f, 0.3f, ActForceApplyMode.Instant, ActForceMode2D.Impulse, force),
                EventKey("round-span", 0f, 0.9f, "round-span"));
            var runner = target.Runner;
            var body = target.Body2D;
            runner.Loop = true;

            PlayAndEnterAtZero(target, asset);
            yield return WaitFixedSteps(2);
            Assert.That(body.linearVelocity, Is.EqualTo(Vector2.zero), "t<0.4 尚未进入 Instant 区间。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.Zero);

            Assert.That(runner.Seek(0.5f), Is.True, "Seek 到 Instant 区间内部 [0.4, 0.7)。");
            Assert.That(runner.CurrentTime, Is.EqualTo(0.5f).Within(1e-4f));
            yield return WaitFixedSteps(5);
            Assert.That(body.linearVelocity, Is.EqualTo(Vector2.zero), "Seek 静默重建进入区间后不补发一次性冲量。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.Zero, "Seek 不补发冲量。");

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
            var appsNextRound = ActRigidbody2DForceNode.DiagnosticInstantApplications;
            Assert.That(vNextRound, Is.EqualTo(3f).Within(0.07f), "下一轮正常进入后第一个物理步施加一次：Δv=3。");
            Assert.That(appsNextRound, Is.EqualTo(1), "下一轮只施加一次。");

            yield return WaitUntil(() => runner.CurrentTime >= 0.75f && runner.CurrentTime < 0.9f, 4f, "下一轮 Instant 区间已退出");
            var vAfterRoundExit = body.linearVelocity.x;
            var appsAfterRoundExit = ActRigidbody2DForceNode.DiagnosticInstantApplications;
            Assert.That(appsAfterRoundExit, Is.EqualTo(1), "同一轮内后续物理步不再施加。");
            Assert.That(vAfterRoundExit, Is.EqualTo(vNextRound).Within(0.02f));
            runner.Stop();

            AppendEvidence(
                "== " + nameof(SeekIntoInstantInterval_DoesNotBackfillImpulse_NextLoopRoundAppliesAgain) + " ==\n" +
                "Loop=true；每轮 0.9 s，Instant 节点 [0.4, 0.7) + Impulse；mass=" + F(mass) + "，force=" + V(force) + " → Δv=3\n" +
                "Play 后 t<0.4：v=" + V2(Vector2.zero) + "；Seek(0.5) 进入区间内部 → 等 5 个物理步：v=" + V2(Vector2.zero) + "，即时施加次数=0（不补发）\n" +
                "回绕至下一轮并进入 [0.45, 0.65)：v=" + F(vNextRound) + "，累计即时施加次数=" + appsNextRound + "（新一轮正常施加一次）；到轮内 t∈[0.75,0.9)：v=" + F(vAfterRoundExit) + "，累计施加次数仍=" + appsAfterRoundExit + "\n" +
                "结论：2D Seek 静默重建不补发进入冲量；随后新一轮正常进入时照常每轮施加一次。");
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
            var elapsed = steps * dt;

            // A：usePoint=true，作用点在质心上方 0.5 m（世界坐标）→ 力矩 r×F 绕 -Z，产生角速度；质心线性加速度不变。
            var a = New2DTarget("Act09_2D_PointEnabled", mass, 0f, withCircleCollider: true);
            var centerA = a.Body2D.worldCenterOfMass;
            var pointA = centerA + new Vector2(0f, 0.5f);
            var torqueA = Cross2D(pointA - centerA, new Vector2(force.x, force.y));
            var inertiaA = a.Body2D.inertia;
            var assetA = NewAsset(Force2D("point-a", 0f, 30f, ActForceApplyMode.Continuous, ActForceMode2D.Force, force,
                usePoint: true, point: new Vector3(pointA.x, pointA.y, 0f)));
            PlayAndEnterAtZero(a, assetA);
            Assert.That(a.Body2D.angularVelocity, Is.EqualTo(0f), "Enter 不施力，尚未产生角速度。");
            yield return WaitFixedSteps(steps);
            var wA = a.Body2D.angularVelocity; // 度/秒
            var vA = a.Body2D.linearVelocity;
            var pointAppsA = ActRigidbody2DForceNode.DiagnosticPointApplications;
            var centerAppsA = ActRigidbody2DForceNode.DiagnosticCenterApplications;
            var expectedDegPerSec = torqueA / inertiaA * elapsed * Mathf.Rad2Deg;
            Assert.That(Mathf.Abs(wA), Is.GreaterThan(5f),
                "启用作用点（作用点在质心 +Y 0.5 m、力沿 +X）应产生力矩/角速度：实测 ω=" + F(wA) + " deg/s");
            Assert.That(Mathf.Sign(wA), Is.EqualTo(Mathf.Sign(torqueA)), "角速度方向与 r×F 力矩方向一致（r×F=" + F(torqueA) + "）。");
            Assert.That(wA, Is.EqualTo(expectedDegPerSec).Within(Mathf.Abs(expectedDegPerSec) * 0.12f),
                "角速度量级 ≈ (r×F)/I × t：实测 " + F(wA) + " deg/s，期望 " + F(expectedDegPerSec) + " deg/s（I=" + F(inertiaA) + " kg·m²）");
            Assert.That(vA.x, Is.EqualTo(expectedV).Within(0.07f), "作用点施力对质心的线性速度增量仍 = force/mass·t = " + F(expectedV));
            Assert.That(pointAppsA, Is.EqualTo(steps), "启用作用点时每个物理步走一次 AddForceAtPosition（10 次）。");
            Assert.That(centerAppsA, Is.Zero, "启用作用点时绝不调用无位置重载 AddForce。");
            a.Runner.Stop(); // 停止 A，避免其持续施力干扰关闭作用点时的诊断计数。

            // B：usePoint=false，但 point 字段仍设成质心上方 0.5 m 的偏移 → 必须忽略 point，只走 AddForce，不产生角速度。
            ActRigidbody2DForceNode.ResetDiagnostics();
            var b = New2DTarget("Act09_2D_PointDisabled", mass, 40f, withCircleCollider: true);
            var centerB = b.Body2D.worldCenterOfMass;
            var pointB = centerB + new Vector2(0f, 0.5f);
            var assetB = NewAsset(Force2D("point-b", 0f, 30f, ActForceApplyMode.Continuous, ActForceMode2D.Force, force,
                usePoint: false, point: new Vector3(pointB.x, pointB.y, 0f)));
            PlayAndEnterAtZero(b, assetB);
            yield return WaitFixedSteps(steps);
            var wB = b.Body2D.angularVelocity;
            var vB = b.Body2D.linearVelocity;
            var pointAppsB = ActRigidbody2DForceNode.DiagnosticPointApplications;
            var centerAppsB = ActRigidbody2DForceNode.DiagnosticCenterApplications;
            Assert.That(Mathf.Abs(wB), Is.LessThan(1e-2f),
                "usePoint=false 时绝不误用带位置重载：即使 point 字段有值也不应有角速度，实测 ω=" + F(wB) + " deg/s");
            Assert.That(vB.x, Is.EqualTo(expectedV).Within(0.07f), "关闭作用点时线性加速度同为 force/mass。");
            Assert.That(centerAppsB, Is.EqualTo(steps), "关闭作用点时每个物理步走一次 AddForce（10 次）。");
            Assert.That(pointAppsB, Is.Zero, "关闭作用点时绝不调用 AddForceAtPosition。");
            b.Runner.Stop();

            AppendEvidence(
                "== " + nameof(Continuous_UsePoint_AppliesTorque_DisabledIgnoresPointAndUsesCenterOverload) + " ==\n" +
                "节点：Continuous + ActForceMode2D.Force；mass=" + F(mass) + "，force=" + V(force) + "，CircleCollider2D r=0.5（I=" + F(inertiaA) + " kg·m²），dt=" + F(dt, 5) + " s，10 个物理步；作用点 = worldCenterOfMass + (0, 0.5)\n" +
                "A) usePoint=true：r=" + V2(pointA - centerA) + "，r×F=" + F(torqueA) + " N·m → 实测 ω=" + F(wA) + " deg/s（" + F(wA * Mathf.Deg2Rad, 3) + " rad/s；期望 " + F(expectedDegPerSec) + " deg/s），v=" + V2(vA) + "；AddForceAtPosition 次数=" + pointAppsA + "，AddForce 次数=" + centerAppsA + "\n" +
                "B) usePoint=false（point 字段仍填 " + V2(pointB) + "，必须被忽略）：实测 ω=" + F(wB) + " deg/s，v=" + V2(vB) + "；AddForce 次数=" + centerAppsB + "，AddForceAtPosition 次数=" + pointAppsB + "\n" +
                "结论：2D 启用作用点用 AddForceAtPosition(force2D, point2D, mode) 产生力矩/角速度且线性加速度不变；关闭作用点绝不使用带位置重载（无角速度、只走 AddForce）。");
        }

        [UnityTest]
        public IEnumerator Instant_ImpulseWithPoint_AddsAngularImpulseOnce_AndLinearImpulseOnce()
        {
            const float mass = 2f;
            var force = new Vector3(2f, 0f, 0f); // Impulse → Δv = 1 m/s；r×J = -1 N·m·s → 角冲量
            var target = New2DTarget("Act09_2D_InstantPoint", mass, 0f, withCircleCollider: true);
            var center = target.Body2D.worldCenterOfMass;
            var point = center + new Vector2(0f, 0.5f);
            var torqueImpulse = Cross2D(point - center, new Vector2(force.x, force.y));
            var inertia = target.Body2D.inertia;
            var expectedDegPerSec = torqueImpulse / inertia * Mathf.Rad2Deg;
            var asset = NewAsset(Force2D("inst-point", 0f, 30f, ActForceApplyMode.Instant, ActForceMode2D.Impulse, force,
                usePoint: true, point: new Vector3(point.x, point.y, 0f)));
            var body = target.Body2D;

            PlayAndEnterAtZero(target, asset);
            Assert.That(body.linearVelocity, Is.EqualTo(Vector2.zero), "Enter 不施力。");
            Assert.That(body.angularVelocity, Is.EqualTo(0f));
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.Zero);

            yield return WaitFixedSteps(1);
            var v1 = body.linearVelocity;
            var w1 = body.angularVelocity;
            var expectedV = force.x / mass; // 1
            Assert.That(v1.x, Is.EqualTo(expectedV).Within(0.04f), "Impulse：Δv = force/mass = 1。");
            Assert.That(Mathf.Abs(w1), Is.GreaterThan(5f),
                "带作用点的一次性冲量产生角速度（r×J=" + F(torqueImpulse) + "）：实测 ω=" + F(w1) + " deg/s");
            Assert.That(Mathf.Sign(w1), Is.EqualTo(Mathf.Sign(torqueImpulse)), "角速度方向与 r×J 一致。");
            Assert.That(w1, Is.EqualTo(expectedDegPerSec).Within(Mathf.Abs(expectedDegPerSec) * 0.12f),
                "一次性角冲量 Δω ≈ (r×J)/I：实测 " + F(w1) + " deg/s，期望 " + F(expectedDegPerSec) + " deg/s（I=" + F(inertia) + "）");
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.EqualTo(1), "瞬时施加一次。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticPointApplications, Is.EqualTo(1), "走一次 AddForceAtPosition。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticCenterApplications, Is.Zero);

            yield return WaitFixedSteps(6);
            var vAfter = body.linearVelocity;
            var wAfter = body.angularVelocity;
            Assert.That(vAfter.x, Is.EqualTo(v1.x).Within(0.02f), "线性冲量只施加一次。");
            Assert.That(wAfter, Is.EqualTo(w1).Within(2f), "角冲量只施加一次，后续物理步不再加力矩。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.EqualTo(1));
            Assert.That(ActRigidbody2DForceNode.DiagnosticPointApplications, Is.EqualTo(1));

            AppendEvidence(
                "== " + nameof(Instant_ImpulseWithPoint_AddsAngularImpulseOnce_AndLinearImpulseOnce) + " ==\n" +
                "节点：Instant + ActForceMode2D.Impulse + usePoint=true；mass=" + F(mass) + "，force=" + V(force) + "，作用点=质心+(0,0.5)，r×F=" + F(torqueImpulse) + "，I=" + F(inertia) + " kg·m²\n" +
                "第 1 个物理步后：v=" + V2(v1) + "（期望 Δv=(1,0)），ω=" + F(w1) + " deg/s（" + F(w1 * Mathf.Deg2Rad, 3) + " rad/s；期望 " + F(expectedDegPerSec) + " deg/s，方向与 r×J 一致），施加次数=1、AddForceAtPosition=1\n" +
                "再 6 个物理步后：v=" + V2(vAfter) + "，ω=" + F(wAfter) + " deg/s，累计施加次数仍=" + ActRigidbody2DForceNode.DiagnosticInstantApplications + "、AddForceAtPosition 仍=" + ActRigidbody2DForceNode.DiagnosticPointApplications + "\n" +
                "结论：2D 带作用点的 Instant Impulse 在第一个物理步一次性施加线性冲量与角冲量，之后不再重复。");
        }

        // ---------------------------------------------------------------- 同一物理步内被 Pause / Stop

        [UnityTest]
        public IEnumerator MidStepPause_ByEarlierActiveNode_BlocksRemainingForceNodeInThatStep_ResumeApplies()
        {
            const float mass = 2f;
            var force = new Vector3(6f, 0f, 0f); // Instant Impulse → Δv = 3
            var target = New2DTarget("Act09_2D_MidStepPause", mass);
            // 规范顺序：轨道 0 的 gate 节点先收到 OnFixedStep，在本步内 Pause Runner；轨道 1 的 Instant 受力节点排在其后。
            var asset = NewAsset(
                new PlayModeFixedStepGateNode { id = "gate-pause", start = 0f, length = 10f, action = 0 },
                Force2D("after-gate", 0f, 10f, ActForceApplyMode.Instant, ActForceMode2D.Impulse, force));
            var runner = target.Runner;
            var body = target.Body2D;

            PlayAndEnterAtZero(target, asset);
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.Zero);
            yield return WaitFixedSteps(1);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Paused), "排在前面的节点在本步内暂停了 Runner。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticFixedStepCalls, Is.Zero,
                "本步被暂停后，后面的受力节点不得再收到固定步钩子。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.Zero,
                "本步被暂停后，后面的 Instant 受力节点本步不得施力。");
            Assert.That(body.linearVelocity, Is.EqualTo(Vector2.zero));

            yield return WaitFixedSteps(5);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Paused));
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.Zero, "暂停期间不补发。");
            Assert.That(body.linearVelocity, Is.EqualTo(Vector2.zero));

            runner.Resume();
            yield return WaitFixedSteps(1);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.EqualTo(1), "Resume 后的下一个物理步正常施加一次。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticFixedStepCalls, Is.EqualTo(1));
            Assert.That(body.linearVelocity.x, Is.EqualTo(force.x / mass).Within(0.05f), "Δv = 6/2 = 3。");
            runner.Stop();

            AppendEvidence(
                "== " + nameof(MidStepPause_ByEarlierActiveNode_BlocksRemainingForceNodeInThatStep_ResumeApplies) + " ==\n" +
                "轨道 0：PlayModeFixedStepGateNode（首个物理步内调用 Runner.Pause()）；轨道 1：[0, 10) Instant + ActForceMode2D.Impulse，mass=" + F(mass) + "，force=" + V(force) + " → Δv=3；gate 在规范顺序中排在受力节点之前\n" +
                "第 1 个物理步后：State=Paused，受力节点固定步钩子次数=0、即时施加次数=0、v=" + V2(Vector2.zero) + "\n" +
                "再等 5 个物理步（仍 Paused）：即时施加次数仍=0、v=" + V2(Vector2.zero) + "\n" +
                "Resume 后 1 个物理步：State=Playing、钩子次数=" + ActRigidbody2DForceNode.DiagnosticFixedStepCalls + "、即时施加次数=" + ActRigidbody2DForceNode.DiagnosticInstantApplications + "、v=" + V2(body.linearVelocity) + "\n" +
                "结论：2D 同一物理步内排在前面的节点暂停 Runner 后，本步剩余受力节点不再施力且暂停期间不补发；Resume 后下一步正常施加。");
        }

        [UnityTest]
        public IEnumerator MidStepStop_ByEarlierActiveNode_BlocksRemainingForceNodeInThatStep_AndNoLateImpulse()
        {
            const float mass = 2f;
            var force = new Vector3(6f, 0f, 0f);
            var target = New2DTarget("Act09_2D_MidStepStop", mass);
            var asset = NewAsset(
                new PlayModeFixedStepGateNode { id = "gate-stop", start = 0f, length = 10f, action = 1 },
                Force2D("after-gate", 0f, 10f, ActForceApplyMode.Instant, ActForceMode2D.Impulse, force));
            var runner = target.Runner;
            var body = target.Body2D;

            PlayAndEnterAtZero(target, asset);
            yield return WaitFixedSteps(1);
            yield return WaitRealSeconds(0.1f);
            yield return WaitFixedSteps(4);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Idle), "排在前面的节点在本步内 Stop 了 Runner。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticFixedStepCalls, Is.Zero,
                "本步被 Stop 后，后面的受力节点不得再收到固定步钩子/施力。");
            Assert.That(ActRigidbody2DForceNode.DiagnosticInstantApplications, Is.Zero, "停止后不补发瞬时冲量。");
            Assert.That(body.linearVelocity, Is.EqualTo(Vector2.zero), "速度保持 0。");
            Assert.That(runner.CurrentTime, Is.Zero);

            AppendEvidence(
                "== " + nameof(MidStepStop_ByEarlierActiveNode_BlocksRemainingForceNodeInThatStep_AndNoLateImpulse) + " ==\n" +
                "轨道 0：PlayModeFixedStepGateNode（首个物理步内调用 Runner.Stop()）；轨道 1：[0, 10) Instant + ActForceMode2D.Impulse，mass=" + F(mass) + "，force=" + V(force) + " → Δv=3；gate 在规范顺序中排在受力节点之前\n" +
                "首个物理步内 Stop 后再真实等待 0.1 s + 4 个物理步：State=" + runner.State + "、CurrentTime=" + F(runner.CurrentTime) + "、受力节点固定步钩子次数=" + ActRigidbody2DForceNode.DiagnosticFixedStepCalls + "、即时施加次数=" + ActRigidbody2DForceNode.DiagnosticInstantApplications + "、v=" + V2(body.linearVelocity) + "\n" +
                "结论：2D 同一物理步内排在前面的节点停止 Runner 后，本步剩余受力节点不施力，停止后也不补发瞬时冲量。");
        }
    }
}
