using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 08「特效 / 特效 Prefab」节点 EditMode 接缝（真实临时 Prefab 资产 + AssetUtils.SpawnLoader 的池化 EditorFallbackLoader）：
    ///  - 发现与默认值（[ActNode("特效","特效 Prefab", PlayModeOnly=true)]、AssetPath&lt;GameObject&gt; prefab、speedMultiplier=1）；
    ///  - 纯逻辑：自然时长 D = max(main.duration + max(main.startDelay))（含未激活子对象、TwoConstants / Curve / TwoCurves、
    ///    多粒子系统取最大、无粒子系统为 0）；倍率 = speedMultiplier × D / length（length 2s vs 4s = 2:1、live length 即时重算）；
    ///  - 结构校验：空路径 / 非法 speedMultiplier → Error；无粒子系统 Prepare 时 Warning 且不阻塞；
    ///  - 资源准备：走 ActPlayback/Runner + 真实 Assets/... Prefab 路径同步加载；失败/类型不匹配 → 定位 Error 且只禁用该节点；
    ///    Stop/重播释放并重新加载；只 Release 一次；同址共享只加载/归还一次且所有 waiter 立即结算；
    ///  - EditMode 门控：Application.isPlaying=false 时即使进入区间也不实例化、不写 simulationSpeed、不触碰源 Prefab。
    /// PlayMode 的真实实例化/销毁/simulationSpeed 与粒子运行表现见 UFlow.Tests.PlayMode。
    /// </summary>
    public class ActVfxPrefabNodeTests : ActAudioVfxTestBase
    {
        // ---------------------------------------------------------------- 发现 / 默认值

        [Test]
        public void Discovery_VfxNode_IsBuiltInPlayModeOnlyNode_WithSpecDefaults()
        {
            var descriptor = ActNodeRegistry.Find<ActVfxPrefabNode>();
            Assert.That(descriptor, Is.Not.Null, "特效 Prefab 节点必须被节点库发现。");
            Assert.That(descriptor.Category, Is.EqualTo("特效"));
            Assert.That(descriptor.DisplayName, Is.EqualTo("特效 Prefab"));
            Assert.That(descriptor.PlayModeOnly, Is.True, "特效 Prefab 只在 Play 模式执行，EditMode 只校验并标记。");
            Assert.That(descriptor.PlayModePreviewMarker, Is.EqualTo(ActNodeDescriptor.PlayModePreviewText));
            Assert.That(ActNodeRegistry.Categories, Does.Contain("特效"));

            var listed = new List<ActNodeDescriptor>(ActNodeRegistry.Search("特效", "特效 Prefab"));
            Assert.That(listed.Exists(d => d.NodeType == typeof(ActVfxPrefabNode)), Is.True, "「特效」分类/搜索应列出特效 Prefab 节点。");
            Assert.That(new List<ActNodeDescriptor>(ActNodeRegistry.Search("特效", "vfx")).Exists(d => d.NodeType == typeof(ActVfxPrefabNode)),
                Is.True, "关键词搜索（vfx）应命中。");

            var node = new ActVfxPrefabNode();
            Assert.That(node.prefab, Is.Not.Null, "prefab 默认非 null 的 AssetPath<GameObject>（空路径，校验 Error）。");
            Assert.That(node.prefab.assetPath, Is.Empty);
            Assert.That(node.speedMultiplier, Is.EqualTo(1f));
            Assert.That(node.length, Is.EqualTo(ActNode.DefaultLength));
            Assert.That(node.start, Is.Zero);
            Assert.That(ActNodeRegistry.GetPlayModePreviewMarker(node), Is.EqualTo("需 Play 模式预览"));
            Assert.That(ActNodeRegistry.IsPlayModeOnly(node), Is.True);
        }

        // ---------------------------------------------------------------- 自然时长 D 纯逻辑

        [Test]
        public void ComputeNaturalDuration_TakesMaxOfDurationPlusMaxStartDelay_AcrossParticleSystems()
        {
            // 2 + 0.5 = 2.5；1 + 0 = 1；0.5 + max(1.5, 2.5) = 3.0 → D = 3.0。
            var prefab = NewVfxPrefab("Act08_MultiPs",
                new ParticleSpec(2f, 0.5f),
                new ParticleSpec(1f),
                new ParticleSpec(0.5f, 2f));
            var systems = prefab.GetComponentsInChildren<ParticleSystem>(true);
            Assert.That(systems.Length, Is.EqualTo(3));
            var main = systems[2].main;
            main.startDelay = new ParticleSystem.MinMaxCurve(1.5f, 2.5f);
            Assert.That(systems[2].main.startDelay.mode, Is.EqualTo(ParticleSystemCurveMode.TwoConstants));

            var natural = ActVfxDuration.ComputeNaturalDuration(prefab, out var count);
            Assert.That(count, Is.EqualTo(3));
            Assert.That(natural, Is.EqualTo(3.0f).Within(1e-4f), "D 是各粒子系统 duration + max(startDelay) 的最大值。");
            Assert.That(ActVfxDuration.GetParticleNaturalDuration(systems[0]), Is.EqualTo(2.5f).Within(1e-4f));
            Assert.That(ActVfxDuration.GetParticleNaturalDuration(systems[1]), Is.EqualTo(1.0f).Within(1e-4f));
            Assert.That(ActVfxDuration.GetParticleNaturalDuration(systems[2]), Is.EqualTo(3.0f).Within(1e-4f));

            // 把最长的那个改短，D 随之重新计算（不缓存旧值）：systems[2] 自然时长 0.25 + 2.5 = 2.75 → max(2.5, 1, 2.75) = 2.75。
            var main2 = systems[2].main;
            main2.duration = 0.25f;
            Assert.That(ActVfxDuration.GetParticleNaturalDuration(systems[2]), Is.EqualTo(2.75f).Within(1e-4f));
            natural = ActVfxDuration.ComputeNaturalDuration(prefab, out count);
            Assert.That(count, Is.EqualTo(3));
            Assert.That(natural, Is.EqualTo(2.75f).Within(1e-4f), "D 随粒子系统配置重新计算，不缓存旧最大值。");

            // 把 systems[0] 的 startDelay 调大：2 + 1.5 = 3.5 → D = 3.5。
            var main0 = systems[0].main;
            main0.startDelay = 1.5f;
            natural = ActVfxDuration.ComputeNaturalDuration(prefab, out count);
            Assert.That(natural, Is.EqualTo(3.5f).Within(1e-4f));
        }

        [Test]
        public void ComputeNaturalDuration_IncludesInactiveNestedChildren_AndClampsNegativeDelayToZero()
        {
            var prefab = NewVfxPrefab("Act08_NestedPs", new ParticleSpec(1f));
            var nested = new GameObject("InactiveNestedParticles");
            nested.transform.SetParent(prefab.transform, false);
            var ps = nested.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.duration = 4f;
            main.startDelay = -3f; // 负 delay 夹为 0 → 自然时长 4.0
            main.loop = false;
            nested.SetActive(false);
            Assert.That(ps.gameObject.activeInHierarchy, Is.False, "嵌套粒子系统处于未激活状态。");

            var natural = ActVfxDuration.ComputeNaturalDuration(prefab, out var count);
            Assert.That(count, Is.EqualTo(2), "GetComponentsInChildren<ParticleSystem>(true) 必须包含未激活对象上的粒子系统。");
            Assert.That(natural, Is.EqualTo(4.0f).Within(1e-4f), "未激活子对象上的粒子系统也参与 D；负 startDelay 按 0 计。");

            nested.SetActive(true);
            main.startDelay = 0.75f;
            natural = ActVfxDuration.ComputeNaturalDuration(prefab, out count);
            Assert.That(natural, Is.EqualTo(4.75f).Within(1e-4f));
        }

        [Test]
        public void ComputeNaturalDuration_InterpretsCurveAndTwoCurvesStartDelay()
        {
            var prefab = NewVfxPrefab("Act08_CurvePs", new ParticleSpec(1f), new ParticleSpec(0.5f));
            var systems = prefab.GetComponentsInChildren<ParticleSystem>(true);

            // Curve：multiplier 2 × 曲线最大值 0.5 = 1.0 → 1 + 1.0 = 2.0。
            var curveMain = systems[0].main;
            curveMain.startDelay = new ParticleSystem.MinMaxCurve(2f,
                new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(1f, 0.5f)));
            Assert.That(systems[0].main.startDelay.mode, Is.EqualTo(ParticleSystemCurveMode.Curve));
            Assert.That(ActVfxDuration.GetParticleNaturalDuration(systems[0]), Is.EqualTo(2.0f).Within(1e-3f));

            // TwoCurves：multiplier 1.5 × max(0.2, 0.8) = 1.2 → 0.5 + 1.2 = 1.7。
            var twoMain = systems[1].main;
            twoMain.startDelay = new ParticleSystem.MinMaxCurve(1.5f,
                new AnimationCurve(new Keyframe(0f, 0.2f), new Keyframe(1f, 0.2f)),
                new AnimationCurve(new Keyframe(0f, 0.8f), new Keyframe(1f, 0.8f)));
            Assert.That(systems[1].main.startDelay.mode, Is.EqualTo(ParticleSystemCurveMode.TwoCurves));
            Assert.That(ActVfxDuration.GetParticleNaturalDuration(systems[1]), Is.EqualTo(1.7f).Within(1e-2f));

            var natural = ActVfxDuration.ComputeNaturalDuration(prefab, out var count);
            Assert.That(count, Is.EqualTo(2));
            Assert.That(natural, Is.EqualTo(2.0f).Within(1e-3f));
        }

        [Test]
        public void ComputeNaturalDuration_NoParticleSystemsOrNull_ReturnsZeroAndZeroCount()
        {
            var plain = NewVfxPrefab("Act08_NoParticles");
            Assert.That(ActVfxDuration.ComputeNaturalDuration(plain, out var count), Is.Zero);
            Assert.That(count, Is.Zero);

            Assert.That(ActVfxDuration.ComputeNaturalDuration(null, out count), Is.Zero);
            Assert.That(count, Is.Zero);
            Assert.That(ActVfxDuration.GetParticleNaturalDuration(null), Is.Zero);
        }

        // ---------------------------------------------------------------- 拉伸公式

        [Test]
        public void Rate_Length2Vs4_Is2To1_AndRecomputedFromLiveLengthAndMultiplier()
        {
            var prefab = NewVfxPrefab("Act08_StretchVfx", new ParticleSpec(2f, 0.5f), new ParticleSpec(1f));
            var natural = ActVfxDuration.ComputeNaturalDuration(prefab, out var count);
            Assert.That(count, Is.EqualTo(2));
            Assert.That(natural, Is.EqualTo(2.5f).Within(1e-4f));

            var node = Vfx("v", MissingVfxAssetPath, 0f, 2f, 1f);
            Assert.That(node.GetPlaybackRate(natural), Is.EqualTo(1.25f).Within(1e-5f), "L=2, D=2.5, speed=1 → 1.25。");
            node.length = 4f;
            Assert.That(node.GetPlaybackRate(natural), Is.EqualTo(0.625f).Within(1e-5f), "L=4, D=2.5, speed=1 → 0.625。");
            var rate2 = node.GetPlaybackRate(natural);
            node.length = 2f;
            var rate4 = node.GetPlaybackRate(natural);
            Assert.That(rate4 / rate2, Is.EqualTo(2.0f).Within(1e-5f), "同一特效节点 length 2s vs 4s 的倍率严格 2:1。");

            node.speedMultiplier = 2f;
            Assert.That(node.GetPlaybackRate(natural), Is.EqualTo(2.5f).Within(1e-5f), "speed=2, L=2 → 2.5。");
            node.length = 4f;
            Assert.That(node.GetPlaybackRate(natural), Is.EqualTo(1.25f).Within(1e-5f), "speed=2, L=4 → 1.25。");
            Assert.That(node.GetPlaybackRate(natural), Is.EqualTo(ActNodeCompileContext.ComputePlaybackRate(natural, node.length, node.speedMultiplier)));

            node.speedMultiplier = 1f;
            node.length = 0.5f;
            Assert.That(node.GetPlaybackRate(natural), Is.EqualTo(5.0f).Within(1e-5f), "压短到 0.5s → 5 倍。");

            // 非法输入：任一参数非正/非有限 → 0（不产生 NaN/Infinity 倍率）。
            node.length = 2f;
            Assert.That(node.GetPlaybackRate(0f), Is.Zero);
            Assert.That(node.GetPlaybackRate(-1f), Is.Zero);
            Assert.That(node.GetPlaybackRate(float.NaN), Is.Zero);
            Assert.That(node.GetPlaybackRate(float.PositiveInfinity), Is.Zero);
            node.length = 0f;
            Assert.That(node.GetPlaybackRate(natural), Is.Zero);
            node.length = float.NaN;
            Assert.That(node.GetPlaybackRate(natural), Is.Zero);
            node.length = 2f;
            node.speedMultiplier = 0f;
            Assert.That(node.GetPlaybackRate(natural), Is.Zero);
            node.speedMultiplier = float.PositiveInfinity;
            Assert.That(node.GetPlaybackRate(natural), Is.Zero);
        }

        // ---------------------------------------------------------------- 结构校验

        [Test]
        public void Validation_EmptyOrMissingPrefabPath_IsLocatedError()
        {
            var node = Vfx("v", string.Empty, 0f, 1f);
            AddTrack(node);
            var problems = ActValidator.Validate(Asset);
            Assert.That(problems.Count, Is.EqualTo(1));
            Assert.That(problems[0].IsError, Is.True);
            Assert.That(problems[0].Message, Does.Contain("特效 Prefab 资源路径为空"));
            Assert.That(problems[0].TrackIndex, Is.Zero);
            Assert.That(problems[0].NodeIndex, Is.Zero);
            Assert.That(problems[0].NodeId, Is.EqualTo("v"));

            node.prefab.assetPath = " \t ";
            problems = ActValidator.Validate(Asset);
            Assert.That(problems.Count, Is.EqualTo(1));
            Assert.That(problems[0].IsError, Is.True);

            node.prefab = null;
            problems = ActValidator.Validate(Asset);
            Assert.That(problems.Count, Is.EqualTo(1));
            Assert.That(problems[0].IsError, Is.True);
        }

        [TestCase(0f)]
        [TestCase(-1f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void Validation_InvalidSpeedMultiplier_IsError(float speed)
        {
            var node = Vfx("v", MissingVfxAssetPath, 0f, 1f, speed);
            AddTrack(node);
            var problems = ActValidator.Validate(Asset);
            Assert.That(problems.Count, Is.EqualTo(1));
            Assert.That(problems[0].IsError, Is.True);
            Assert.That(problems[0].Message, Does.Contain("speedMultiplier 必须为正的有限数值").And.Contain("当前"));
            Assert.That(problems[0].NodeId, Is.EqualTo("v"));
        }

        [TestCase(0.01f)]
        [TestCase(0.5f)]
        [TestCase(1f)]
        [TestCase(2.5f)]
        public void Validation_ValidSpeedMultiplier_HasNoProblems(float speed)
        {
            var node = Vfx("v", MissingVfxAssetPath, 0f, 1f, speed);
            AddTrack(node);
            var problems = ActValidator.Validate(Asset, Target);
            Assert.That(problems, Is.Empty, Describe(problems));
        }

        // ---------------------------------------------------------------- 资源准备 / 失败 / 取消 / EditMode 门控

        [Test]
        public void Play_RealPrefab_InEditModeNeverInstantiates_AndSourcePrefabUntouched()
        {
            var prefabPath = CreateVfxPrefabAsset("Act08_EditGateVfx.prefab", new ParticleSpec(2f, 0.5f), new ParticleSpec(1f));
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null, "Temporary prefab asset must load: " + prefabPath);
            var sourceSystems = prefab.GetComponentsInChildren<ParticleSystem>(true);
            Assert.That(sourceSystems.Length, Is.EqualTo(2));
            foreach (var ps in sourceSystems)
            {
                Assert.That(ps.main.simulationSpeed, Is.EqualTo(1f), "源 Prefab 初始 simulationSpeed = 1。");
            }

            AddTrack(Vfx("v", prefabPath, 0f, 1f));
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "EditorFallbackLoader 同步加载真实 Prefab；Play 返回时已就绪。");
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { prefabPath }), "特效节点按 GameObject 类型加载真实 Prefab 路径。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.Zero);
            Assert.That(Target.transform.childCount, Is.Zero);

            Runner.Tick(0f); // 进入 [0,1)：EditMode 只校验，不实例化
            Assert.That(Target.transform.childCount, Is.Zero, "EditMode 下不得实例化特效 Prefab。");
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticActiveInstances, Is.Zero);
            foreach (var ps in sourceSystems)
            {
                Assert.That(ps.main.simulationSpeed, Is.EqualTo(1f), "EditMode 下不得改写源 Prefab 的 simulationSpeed。");
            }

            Runner.Tick(0.4f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Target.transform.childCount, Is.Zero);
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { prefabPath }), "会话进行中仍持有已加载地址。");

            Runner.Tick(0.6f); // t=1.0 自然结束
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(LoadedAddresses(), Is.Empty, "已接受地址在会话结束时恰好释放一次。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(Target.transform.childCount, Is.Zero);
            Assert.That(Runner.Problems.FindAll(p => p.IsError), Is.Empty, Describe(Runner.Problems));
            Runner.Stop();
        }

        [Test]
        public void Prepare_NoParticleSystemPrefab_WarnsAndStillPlays()
        {
            var plainPrefabPath = CreateVfxPrefabAsset("Act08_PlainPrefab.prefab"); // 没有任何 ParticleSystem
            AddTrack(Vfx("v", plainPrefabPath, 0f, 1f));
            var started = 0;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "无粒子系统只是 Warning，不阻塞播放。");
            Assert.That(started, Is.EqualTo(1));
            Assert.That(Runner.Problems.FindAll(p => p.IsError), Is.Empty, Describe(Runner.Problems));
            var warnings = Runner.Problems.FindAll(p => !p.IsError);
            Assert.That(warnings.Count, Is.EqualTo(1), Describe(Runner.Problems));
            Assert.That(warnings[0].Message, Does.Contain("没有 ParticleSystem").And.Contain(plainPrefabPath).And.Contain("原样实例化"));
            Assert.That(warnings[0].TrackIndex, Is.Zero);
            Assert.That(warnings[0].NodeIndex, Is.Zero);
            Assert.That(warnings[0].NodeId, Is.EqualTo("v"));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { plainPrefabPath }));

            Runner.Tick(0f);
            Assert.That(Target.transform.childCount, Is.Zero, "EditMode 下仍不实例化。");
            Runner.Tick(1.0f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.Zero);
        }

        [Test]
        public void Play_MissingAndWrongTypeAssets_DisableOnlyThatNode_WithLocatedNodeErrors()
        {
            var goodPath = CreateVfxPrefabAsset("Act08_LoadFailureGood.prefab", new ParticleSpec(1f));
            AddTrack(Vfx("bad", MissingVfxAssetPath, 0f, 1f));
            AddTrack(Vfx("good", goodPath, 0f, 1f));
            var failed = 0;
            var completed = 0;
            var started = 0;
            Runner.Failed += _ => failed++;
            Runner.Completed += _ => completed++;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "单节点加载失败只禁用该节点；其余节点照常就绪并开始，不挂起、不进入 Error。");
            Assert.That(failed, Is.Zero);
            Assert.That(started, Is.EqualTo(1));
            Assert.That(Runner.LastError, Is.Null);
            var errors = Runner.Problems.FindAll(p => p.IsError);
            Assert.That(errors.Count, Is.EqualTo(1), Describe(Runner.Problems));
            Assert.That(errors[0].Scope, Is.EqualTo(ActProblemScope.Node));
            Assert.That(errors[0].BlocksPlayback, Is.False);
            Assert.That(errors[0].Message, Does.Contain("特效 Prefab 加载失败").And.Contain(MissingVfxAssetPath));
            Assert.That(errors[0].TrackIndex, Is.Zero);
            Assert.That(errors[0].NodeIndex, Is.Zero);
            Assert.That(errors[0].NodeId, Is.EqualTo("bad"));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { goodPath }), "失败地址不进入已加载集合。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.Zero);
            Assert.That(Target.transform.childCount, Is.Zero);

            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "时间线按 Duration 安全播完。");
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1), "只归还好地址一次；失败地址不 Release。");
            Assert.That(Target.transform.childCount, Is.Zero);

            // 真实存在但不是 GameObject 的资产：只禁用该节点，其余时间线照常完成。
            Runner.Stop();
            Asset.tracks.Clear();
            AddTrack(Vfx("wrongtype", ExistingClipPath, 0f, 1f));
            Assert.That(Runner.Play(Asset), Is.True, "真实 AudioClip 路径不是 GameObject → 只禁用该节点，Play 仍成功。");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.LastError, Is.Null);
            errors = Runner.Problems.FindAll(p => p.IsError);
            Assert.That(errors.Count, Is.EqualTo(1), Describe(Runner.Problems));
            Assert.That(errors[0].Scope, Is.EqualTo(ActProblemScope.Node));
            Assert.That(errors[0].BlocksPlayback, Is.False);
            Assert.That(errors[0].Message, Does.Contain("特效 Prefab 加载失败").And.Contain(ExistingClipPath));
            Assert.That(errors[0].NodeId, Is.EqualTo("wrongtype"));
            Assert.That(errors[0].TrackIndex, Is.Zero);
            Assert.That(errors[0].NodeIndex, Is.Zero);
            Assert.That(LoadedAddresses(), Is.Empty, "类型不匹配的加载从未被受理。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1), "累计只受理过前一阶段的好地址。");
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));

            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(2));
            Assert.That(failed, Is.Zero);
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.Zero);
            Assert.That(Target.transform.childCount, Is.Zero);
        }

        [Test]
        public void Play_SharedAddress_SynchronousLoader_AllWaitersSettle_PlaysImmediately_AndReleasesOnce()
        {
            var prefabPath = CreateVfxPrefabAsset("Act08_SharedSyncVfx.prefab", new ParticleSpec(1f), new ParticleSpec(0.5f));
            AddTrack(Vfx("a", prefabPath, 0f, 0.5f));
            AddTrack(Vfx("b", prefabPath, 0f, 0.5f));

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "同址共享 + 同步完成 loader：后注册的 waiter 必须立即结算，不能永久停在 Preparing。");
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { prefabPath }), "同一地址只加载一次并只登记一个已加载键。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1));

            Runner.Tick(0.25f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.Problems.FindAll(p => p.IsError), Is.Empty, Describe(Runner.Problems));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { prefabPath }));
            Runner.Tick(0.3f); // t=0.55，两节点均已退出（EditMode 不实例化）
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(LoadedAddresses(), Is.Empty, "共享地址会话结束只释放一次。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(Target.transform.childCount, Is.Zero, "EditMode 下始终无实例。");
        }

        [Test]
        public void Playback_DirectKernel_SharedSyncAddress_ActiveSetHandsOff_BetweenAdjacentNodes()
        {
            var prefabPath = CreateVfxPrefabAsset("Act08_KernelSharedVfx.prefab", new ParticleSpec(1f));
            AddTrack(Vfx("a", prefabPath, 0f, 0.5f), Vfx("b", prefabPath, 0.5f, 0.5f));

            var playback = ActPlayback.Compile(Asset, Target, Runner, Loader);
            Assert.That(playback.HasErrors, Is.False, Describe(playback.Problems));
            Assert.That(playback.Prepare(null), Is.True, "同步 loader 下同址两个 waiter 都必须同步结算。");
            Assert.That(playback.IsPrepared, Is.True, Describe(playback.Problems));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { prefabPath }));
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1));

            playback.Advance(0.25f);
            Assert.That(playback.IsNodeActive(0), Is.True);
            Assert.That(playback.IsNodeActive(1), Is.False);
            playback.Advance(0.25f); // t=0.5 交接
            Assert.That(playback.IsNodeActive(0), Is.False);
            Assert.That(playback.IsNodeActive(1), Is.True);
            Assert.That(Target.transform.childCount, Is.Zero, "EditMode 下进入区间不实例化。");
            playback.Advance(0.5f); // t=1.0 结束
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(playback.HasErrors, Is.False, Describe(playback.Problems));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { prefabPath }),
                "直接内核模式须 Dispose 才释放会话资源（与 Runner 自然结束的 Dispose 一致）。");
            playback.Dispose();
            Assert.That(LoadedAddresses(), Is.Empty, "会话 Dispose 对共享地址只 Release 一次。");
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            playback.Dispose();
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1), "Dispose 幂等，不重复 Release。");
        }

        [Test]
        public void Play_SharedAddress_SyncFailingLoader_TwoNodes_DisablesBothWithLocatedErrors_NoRelease()
        {
            AddTrack(Vfx("a", MissingVfxAssetPath, 0f, 0.5f));
            AddTrack(Vfx("b", MissingVfxAssetPath, 0f, 0.5f));
            var failed = 0;
            var started = 0;
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(Asset), Is.True, "同步失败只禁用坏节点；Play 仍成功，不挂起。");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(failed, Is.Zero);
            Assert.That(started, Is.EqualTo(1));
            Assert.That(Runner.LastError, Is.Null);
            var errors = Runner.Problems.FindAll(p => p.IsError);
            Assert.That(errors.Count, Is.EqualTo(2), "共享地址的两个 waiter 都应报告节点局部 Error：" + Describe(Runner.Problems));
            Assert.That(errors.All(p => p.Scope == ActProblemScope.Node && !p.BlocksPlayback), Is.True, Describe(Runner.Problems));
            Assert.That(errors.FindAll(p => p.Message.Contains("特效 Prefab 加载失败") && p.Message.Contains(MissingVfxAssetPath)).Count,
                Is.EqualTo(2), Describe(Runner.Problems));
            Assert.That(errors.FindAll(p => p.NodeId == "a" && p.TrackIndex == 0 && p.NodeIndex == 0).Count, Is.EqualTo(1));
            Assert.That(errors.FindAll(p => p.NodeId == "b" && p.TrackIndex == 1 && p.NodeIndex == 0).Count, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.Empty, "失败地址从未被受理。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.Zero);

            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "全坏会话仍按 Duration 安全播完。");
            Assert.That(failed, Is.Zero);
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.Zero, "失败地址未受理，不产生 Release。");
            Assert.That(Target.transform.childCount, Is.Zero);
        }

        [Test]
        public void Play_StopImmediately_ReleasesOnce_AndReplayLoadsFreshSession()
        {
            var prefabPath = CreateVfxPrefabAsset("Act08_StopImmediatelyVfx.prefab", new ParticleSpec(1f));
            AddTrack(Vfx("v", prefabPath, 0f, 1f));
            var states = new List<ActRunnerState>();
            Runner.StateChanged += r => states.Add(r.State);

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { prefabPath }));
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1));

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(LoadedAddresses(), Is.Empty, "尚未进入任何区间的会话停止也必须释放已接受地址。");
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(Target.transform.childCount, Is.Zero);
            Runner.Stop();
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1), "重复 Stop 幂等，不重复归还。");

            // 重播：新会话重新加载（不缓存旧会话结果）。
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { prefabPath }), "重播重新从加载器取得地址。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(2));
            Runner.Tick(0f);
            Runner.Tick(0.5f);
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(2));
            Assert.That(states, Does.Contain(ActRunnerState.Playing));
            Assert.That(Target.transform.childCount, Is.Zero);
        }

        [Test]
        public void Play_StopMidInterval_AndReplay_AreCleanInEditMode()
        {
            var prefabPath = CreateVfxPrefabAsset("Act08_ReplayVfx.prefab", new ParticleSpec(1f));
            AddTrack(Vfx("v", prefabPath, 0f, 1f));

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { prefabPath }));
            Runner.Tick(0.25f);
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(Target.transform.childCount, Is.Zero);
            Runner.Stop();
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1), "重复 Stop 幂等。");

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { prefabPath }), "重播重新加载。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(2), "重播重新加载。");
            Runner.Tick(0f);
            Assert.That(Target.transform.childCount, Is.Zero);
            Runner.Tick(1.0f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(2));
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.Zero);
        }

        [Test]
        public void Compile_InvalidConfiguration_DisablesOnlyInvalidNodes_WithLocatedErrors_WithoutHanging()
        {
            var validPrefabPath = CreateVfxPrefabAsset("Act08_InvalidSpeedVfx.prefab", new ParticleSpec(1f));
            AddTrack(Vfx("empty", "   ", 0f, 1f));
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(LoadedAddresses(), Is.Empty, "空路径不会发起加载。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.Zero);
            var emptyErrors = Runner.Problems.FindAll(p => p.IsError);
            Assert.That(emptyErrors.Count, Is.EqualTo(1), Describe(Runner.Problems));
            Assert.That(emptyErrors[0].NodeId, Is.EqualTo("empty"));
            Assert.That(emptyErrors[0].Scope, Is.EqualTo(ActProblemScope.Node));
            Assert.That(emptyErrors[0].BlocksPlayback, Is.False);
            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));

            Asset.tracks.Clear();
            AddTrack(Vfx("speed", validPrefabPath, 0f, 1f, 0f));
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(LoadedAddresses(), Is.Empty, "非法 speedMultiplier 节点在加载前被禁用，不会加载真实 Prefab 路径。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.Zero);
            Assert.That(Runner.Problems.FindAll(p => p.IsError).Any(p => p.Message.Contains("speedMultiplier") &&
                                                                        p.Scope == ActProblemScope.Node && !p.BlocksPlayback), Is.True,
                Describe(Runner.Problems));
            Runner.Stop();

            Asset.tracks.Clear();
            AddTrack(Vfx("noloader", validPrefabPath, 0f, 1f));
            var playback = ActPlayback.Compile(Asset, Target, null, null);
            Assert.That(playback.HasErrors, Is.True);
            Assert.That(playback.HasBlockingErrors, Is.False);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
            Assert.That(playback.Problems.FindAll(p => p.IsError).Any(p => p.Message.Contains("没有可用的资源加载器") &&
                                                                        p.Scope == ActProblemScope.Node), Is.True,
                Describe(playback.Problems));
            playback.Dispose();

            // 无目标：全局（Act 范围）错误仍阻塞。
            playback = ActPlayback.Compile(Asset, null, null, Loader);
            Assert.That(playback.HasErrors, Is.True);
            Assert.That(playback.HasBlockingErrors, Is.True);
            Assert.That(playback.Problems.Any(p => p.Message.Contains("没有目标 GameObject")), Is.True, Describe(playback.Problems));
            playback.Dispose();
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.Zero);
        }

        [Test]
        public void Play_RunnerOwnedLoader_IsSpawnedFromFrameworkPool_AndReturnedOnStopAndCompletion()
        {
            var prefabPath = CreateVfxPrefabAsset("Act08_OwnedVfx.prefab", new ParticleSpec(1f));
            Runner.SetAssetLoader(null);
            AddTrack(Vfx("v", prefabPath, 0f, 1f));
            Assert.That(Runner.AssetLoader, Is.Null, "清空注入后、尚未 Play 时没有加载器。");

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            var firstOwned = Runner.AssetLoader;
            Assert.That(firstOwned, Is.Not.Null, "Runner 通过 AssetUtils.SpawnLoader 自行取得加载器。");
            Assert.That(firstOwned, Is.Not.SameAs(Loader), "清空注入后不再借用测试基类加载器。");
            Assert.That(firstOwned.spawned, Is.True);
            Assert.That(LoadedAddressesOf(firstOwned), Is.EqualTo(new[] { prefabPath }));
            Assert.That(LoadedAddresses(), Is.Empty, "基类注入的加载器未被触碰。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1));
            Runner.Tick(0.25f);
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.AssetLoader, Is.Null, "Stop 归还 Runner 自有加载器。");
            Assert.That(firstOwned.spawned, Is.False, "归还后加载器回到池中（Deinit）。");
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            Runner.Stop();
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1), "重复 Stop 不重复归还/释放。");

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            var secondOwned = Runner.AssetLoader;
            Assert.That(secondOwned, Is.Not.Null, "新会话重新从框架池取得自有加载器。");
            Assert.That(secondOwned.spawned, Is.True, "池化加载器复用时已重新 Init。");
            Assert.That(LoadedAddressesOf(secondOwned), Is.EqualTo(new[] { prefabPath }));
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(2));
            Runner.Tick(0f);
            Runner.Tick(1.0f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.AssetLoader, Is.Null, "自然结束归还自有加载器。");
            Assert.That(secondOwned.spawned, Is.False);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(2));
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(Target.transform.childCount, Is.Zero);
        }
    }
}
