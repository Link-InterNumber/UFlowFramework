using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEngine;
using UnityEngine.TestTools;

namespace PowerCellStudio.Tests.PlayMode
{
    /// <summary>PlayMode 物理测试中的一个真实目标：ActRunner + 可选 3D Rigidbody / 2D Rigidbody2D。</summary>
    public sealed class PlayModePhysicsTarget
    {
        public GameObject GameObject;
        public ActRunner Runner;
        public Rigidbody Body3D;
        public Rigidbody2D Body2D;

        public Transform Transform => GameObject.transform;
    }

    /// <summary>
    /// 09 PlayMode 测试专用探针节点：在固定物理步钩子内把所属 ActRunner 暂停（action=0）或停止（action=1）一次，
    /// 用来验证“同一个物理步内被 Pause/Stop 后，排在其后的受力节点本步不得施力”。不带 [ActNode]，不进入节点库。
    /// </summary>
    [Serializable]
    public sealed class PlayModeFixedStepGateNode : ActNode
    {
        public int action;

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            return new GateRuntime(context == null ? null : context.Runner, action);
        }

        private sealed class GateRuntime : ActNodeRuntime
        {
            private readonly ActRunner _runner;
            private readonly int _action;
            private bool _triggered;

            public GateRuntime(ActRunner runner, int action)
            {
                _runner = runner;
                _action = action;
            }

            public override void OnFixedStep(float fixedDeltaTime)
            {
                if (_triggered || _runner == null)
                {
                    return;
                }

                _triggered = true;
                if (_action == 1)
                {
                    _runner.Stop();
                }
                else
                {
                    _runner.Pause();
                }
            }
        }
    }

    /// <summary>
    /// 09 受力节点 PlayMode 测试基类：创建临时目标（ActRunner + Rigidbody / Rigidbody2D，逐对象关闭重力与阻尼，
    /// 不修改项目 Physics / Physics2D 设置）、内存 ActAsset、经 <see cref="AssetUtils.SpawnLoader"/> 创建并注入的真实
    /// UFlow 加载器（Editor PlayMode 下为同步的 EditorFallbackLoader）；UnityTearDown 销毁全部对象、把测试持有的加载器
    /// 归还给 AssetUtils 池并等待两帧；提供真实实测数据的证据文件追加写入（`.scratch/act-editor-rebuild/evidence/`）。
    /// </summary>
    public abstract class PlayModePhysicsTestBase
    {
        private const string EvidenceDir = ".scratch/act-editor-rebuild/evidence";
        private static readonly Dictionary<string, StringBuilder> EvidenceBuffers =
            new Dictionary<string, StringBuilder>(StringComparer.Ordinal);

        protected readonly List<GameObject> Targets = new List<GameObject>();
        protected readonly List<ActAsset> Assets = new List<ActAsset>();
        protected IAssetLoader Loader { get; private set; }

        /// <summary>本测试类写出的实测数据文件名（位于 `.scratch/act-editor-rebuild/evidence/`）。</summary>
        protected abstract string EvidenceFileName { get; }

        [OneTimeSetUp]
        public void PhysicsEvidenceSetUp()
        {
            // 每次运行每个测试类重新累积本类证据（同类各测试按执行顺序追加，首次写入覆盖上一轮运行的文件）。
            EvidenceBuffers.Remove(EvidenceFileName);
        }

        [UnitySetUp]
        public IEnumerator BaseSetUp()
        {
            Time.timeScale = 1f;
            ActRigidbodyForceNode.ResetDiagnostics();
            ActRigidbody2DForceNode.ResetDiagnostics();
            Loader = AssetUtils.SpawnLoader("PlayModePhysicsTestBase");
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator BaseTearDown()
        {
            try
            {
                for (var i = 0; i < Targets.Count; i++)
                {
                    var target = Targets[i];
                    if (target == null)
                    {
                        continue;
                    }

                    var runner = target.GetComponent<ActRunner>();
                    if (runner != null)
                    {
                        runner.Dispose();
                    }

                    UnityEngine.Object.Destroy(target);
                }

                Targets.Clear();
                for (var i = 0; i < Assets.Count; i++)
                {
                    if (Assets[i] != null)
                    {
                        UnityEngine.Object.Destroy(Assets[i]);
                    }
                }

                Assets.Clear();
            }
            finally
            {
                // Runner 只借用注入的加载器、不负责归还；目标都 Dispose 之后由测试基类把加载器归还给 AssetUtils 池，
                // 保证即使测试中途失败（仍有活动 Runner）也不会泄漏一次 Spawn。
                if (Loader != null)
                {
                    AssetUtils.DeSpawnLoader(Loader);
                    Loader = null;
                }
            }

            yield return null;
            yield return null;
            Time.timeScale = 1f;
            ActRigidbodyForceNode.ResetDiagnostics();
            ActRigidbody2DForceNode.ResetDiagnostics();
        }

        // ---------------------------------------------------------------- 构造辅助

        /// <summary>创建带 ActRunner + 3D Rigidbody 的目标：关闭重力/阻尼，放到远离原点的位置，默认 AutoUpdate=true。</summary>
        protected PlayModePhysicsTarget New3DTarget(string name, float mass, float offsetX = 0f, bool withSphereCollider = false)
        {
            var go = new GameObject(name);
            go.transform.position = new Vector3(600f + offsetX, 600f, 600f);
            var runner = go.AddComponent<ActRunner>();
            runner.AutoUpdate = true;
            runner.SetAssetLoader(Loader);
            var body = go.AddComponent<Rigidbody>();
            body.useGravity = false;
            body.mass = mass;
            body.linearDamping = 0f;
            body.angularDamping = 0f;
            body.maxAngularVelocity = 100f;
            body.sleepThreshold = 0f;
            body.interpolation = RigidbodyInterpolation.None;
            if (withSphereCollider)
            {
                var collider = go.AddComponent<SphereCollider>();
                collider.radius = 0.5f;
            }

            Targets.Add(go);
            return new PlayModePhysicsTarget { GameObject = go, Runner = runner, Body3D = body };
        }

        /// <summary>创建带 ActRunner + Rigidbody2D 的目标：gravityScale=0、阻尼=0、Dynamic，放到远离原点的位置。</summary>
        protected PlayModePhysicsTarget New2DTarget(string name, float mass, float offsetX = 0f, bool withCircleCollider = false)
        {
            var go = new GameObject(name);
            go.transform.position = new Vector3(1200f + offsetX, 1200f, 0f);
            var runner = go.AddComponent<ActRunner>();
            runner.AutoUpdate = true;
            runner.SetAssetLoader(Loader);
            var body = go.AddComponent<Rigidbody2D>();
            body.bodyType = RigidbodyType2D.Dynamic;
            body.gravityScale = 0f;
            body.mass = mass;
            body.linearDamping = 0f;
            body.angularDamping = 0f;
            body.sleepMode = RigidbodySleepMode2D.NeverSleep;
            body.constraints = RigidbodyConstraints2D.None;
            if (withCircleCollider)
            {
                var collider = go.AddComponent<CircleCollider2D>();
                collider.radius = 0.5f;
            }

            Targets.Add(go);
            return new PlayModePhysicsTarget { GameObject = go, Runner = runner, Body2D = body };
        }

        protected ActAsset NewAsset(params ActNode[] nodes)
        {
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            for (var i = 0; i < nodes.Length; i++)
            {
                var track = ActTrack.CreateDefault(i + 1);
                track.nodes.Add(nodes[i]);
                asset.tracks.Add(track);
            }

            Assets.Add(asset);
            return asset;
        }

        protected static ActRigidbodyForceNode Force3D(string id, float start, float length,
            ActForceApplyMode mode, ForceMode forceMode, Vector3 force, bool usePoint = false, Vector3 point = default)
        {
            return new ActRigidbodyForceNode
            {
                id = id,
                start = start,
                length = length,
                mode = mode,
                forceMode = forceMode,
                force = force,
                usePoint = usePoint,
                point = point
            };
        }

        protected static ActRigidbody2DForceNode Force2D(string id, float start, float length,
            ActForceApplyMode mode, ActForceMode2D forceMode, Vector3 force, bool usePoint = false, Vector3 point = default)
        {
            return new ActRigidbody2DForceNode
            {
                id = id,
                start = start,
                length = length,
                mode = mode,
                forceMode = forceMode,
                force = force,
                usePoint = usePoint,
                point = point
            };
        }

        protected static ActEventKeyNode EventKey(string id, float start, float length, string key)
        {
            return new ActEventKeyNode { id = id, start = start, length = length, key = key };
        }

        /// <summary>与真实 ActRunner.Update 相同的自动推进一起启动：Play 后立刻 Tick(0) 让 [0, ...) 节点立即进入。</summary>
        protected static void PlayAndEnterAtZero(PlayModePhysicsTarget target, ActAsset asset)
        {
            Assert.That(target.Runner.Play(asset), Is.True,
                "Play 应成功（真实目标 + 合法配置）：" + Describe(target.Runner.Problems));
            Assert.That(target.Runner.State, Is.EqualTo(ActRunnerState.Playing));
            target.Runner.Tick(0f);
        }

        protected static string Describe(IReadOnlyList<ActProblem> problems)
        {
            if (problems == null)
            {
                return "<null>";
            }

            var parts = new List<string>();
            for (var i = 0; i < problems.Count; i++)
            {
                var p = problems[i];
                parts.Add((p.IsError ? "Error" : "Warning") + " T" + p.TrackIndex + " N" + p.NodeIndex + " [" + p.NodeId +
                          "]: " + p.Message);
            }

            return string.Join(" | ", parts);
        }

        protected static string F(float value, int decimals = 4)
        {
            return value.ToString("0." + new string('#', decimals), CultureInfo.InvariantCulture);
        }

        protected static string V(Vector3 value)
        {
            return "(" + F(value.x) + ", " + F(value.y) + ", " + F(value.z) + ")";
        }

        protected static string V2(Vector2 value)
        {
            return "(" + F(value.x) + ", " + F(value.y) + ")";
        }

        /// <summary>等待 <paramref name="count"/> 个真实 Unity 物理步（每个 FixedUpdate 完成后恢复）。</summary>
        protected static IEnumerator WaitFixedSteps(int count)
        {
            for (var i = 0; i < count; i++)
            {
                yield return new WaitForFixedUpdate();
            }
        }

        /// <summary>每帧轮询直到条件成立；超过实时超时则让测试失败并输出描述。</summary>
        protected static IEnumerator WaitUntil(Func<bool> condition, float timeoutSeconds, string description)
        {
            var deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline)
                {
                    Assert.Fail("等待超时（" + F(timeoutSeconds, 2) + " s）：" + description);
                }

                yield return null;
            }
        }

        /// <summary>按真实时间（不受 timeScale 影响）等待，用于观察停止后不再有后续轮次/迟到施力。</summary>
        protected static IEnumerator WaitRealSeconds(float seconds)
        {
            yield return new WaitForSecondsRealtime(seconds);
        }

        // ---------------------------------------------------------------- 实测证据

        /// <summary>追加一段实测数据并立即写盘（同一次 PlayMode 运行中按测试执行顺序累积）。</summary>
        protected void AppendEvidence(string section)
        {
            if (!EvidenceBuffers.TryGetValue(EvidenceFileName, out var builder))
            {
                builder = new StringBuilder();
                builder.AppendLine("Act 09 PlayMode 物理实测证据（真实 Unity Rigidbody / Rigidbody2D + FixedUpdate；非模拟）");
                builder.AppendLine("环境：Unity " + Application.unityVersion + " (" + (Application.isEditor ? "WindowsEditor" : "Player") +
                                   "), Editor Mono, CPU " + SystemInfo.processorType + " x" + SystemInfo.processorCount + ", run(UTC) " +
                                   DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                builder.AppendLine("约定：AutoUpdate=true，由 Unity FixedUpdate -> ActRunner.FixedUpdate -> ActPlayback.PhysicsStep 施力；" +
                                   "Time.fixedDeltaTime=" + F(Time.fixedDeltaTime, 5) + " s；目标逐对象 useGravity=false / gravityScale=0、damping=0；" +
                                   "未修改项目 Physics / Physics2D 设置。");
                builder.AppendLine("Δv 期望按“实际施加次数 × 每步增量”计算：Force/Impulse 每步 Δv = force / mass × dt（冲量一次 = force / mass）；" +
                                   "Acceleration 每步 Δv = force × dt；VelocityChange 一次 Δv = force。");
                builder.AppendLine();
                EvidenceBuffers[EvidenceFileName] = builder;
            }

            builder.AppendLine(section.TrimEnd());
            builder.AppendLine();
            try
            {
                var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                var dir = Path.Combine(projectRoot, EvidenceDir);
                if (Directory.Exists(dir))
                {
                    File.WriteAllText(Path.Combine(dir, EvidenceFileName), builder.ToString());
                }
                else
                {
                    TestContext.Progress.WriteLine("[ACT09 EVIDENCE] evidence dir missing: " + dir);
                }
            }
            catch (Exception exception)
            {
                TestContext.Progress.WriteLine("[ACT09 EVIDENCE] file write skipped: " + exception.Message);
            }

            TestContext.Progress.WriteLine("[ACT09 EVIDENCE] " + EvidenceFileName + " :: " + section);
        }
    }
}
