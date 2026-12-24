using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>UI Toolkit 测试辅助：模拟点击真实 Button（调用其 Clickable 的 Invoke，等价一次真实点击）。</summary>
    public static class ActAnimationUiTest
    {
        public static void Click(UnityEngine.UIElements.Button button)
        {
            Assert.That(button, Is.Not.Null, "button");
            Assert.That(button.enabledSelf, Is.True, "Cannot click a disabled button: " + button.name);
            var invoke = typeof(UnityEngine.UIElements.Clickable).GetMethod("Invoke",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(invoke, Is.Not.Null, "UI Toolkit Clickable.Invoke(EventBase) must exist for simulated clicks.");
            using (var clickEvent = UnityEngine.UIElements.ClickEvent.GetPooled())
            {
                clickEvent.target = button;
                invoke.Invoke(button.clickable, new object[] { clickEvent });
            }
        }
    }

    /// <summary>动画测试用片段：所有曲线都是线性的，便于用采样后的属性值反推源时间。</summary>
    public static class AnimationTestClips
    {
        public const string PositionXChannel = "localPosition.x";

        /// <summary>沿 Transform.localPosition.x 线性 0→endValue 的片段；自然时长 = duration。Linear clip for source-time probing.</summary>
        public static AnimationClip LinearPositionX(float duration = 1f, float endValue = 10f, string name = "Act07_TestClip",
            WrapMode wrapMode = WrapMode.ClampForever)
        {
            var clip = new AnimationClip { name = name, wrapMode = wrapMode };
            clip.SetCurve(string.Empty, typeof(Transform), PositionXChannel,
                AnimationCurve.Linear(0f, 0f, duration, endValue));
            return clip;
        }
    }

    /// <summary>
    /// 07 动画节点测试基类：每个测试一个临时目标 + Animator（原 controller 指向夹具级临时 AnimatorController 资产，
    /// 可在测试里改 enabled/applyRootMotion/cullingMode）、一个内存 ActAsset，以及一个由
    /// <see cref="AssetUtils.SpawnLoader"/> 借来的真实池化 <c>EditorFallbackLoader</c>（注入 Runner；Runner 只借用不归还，
    /// 由本基类 TearDown 归还池）。节点 clip 一律指向 <see cref="TempFolder"/> 下按需创建的真实临时 .anim 资产
    /// （<see cref="CreateTempClipPath"/> / <see cref="CreateTempZeroLengthClip"/>），TearDown 删除；不改任何既有资源。
    /// </summary>
    public abstract class ActAnimationTestBase : ActRuntimeTestBase
    {
        private string _tempFolder;
        private readonly List<string> _tempClipPaths = new List<string>();
        private readonly List<IAssetLoader> _extraLoaders = new List<IAssetLoader>();
        private readonly List<ActRunner> _extraRunners = new List<ActRunner>();

        protected string TempFolder => _tempFolder;
        protected RuntimeAnimatorController OriginalController { get; private set; }
        protected Animator Animator { get; private set; }
        protected IAssetLoader Loader { get; private set; }
        protected ActAsset Asset { get; private set; }

        [OneTimeSetUp]
        public void AnimationFixtureSetUp()
        {
            _tempFolder = "Assets/__Act07Tests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_tempFolder));
            OriginalController = AnimatorController.CreateAnimatorControllerAtPath(_tempFolder + "/Original.controller");
            Assert.That(OriginalController, Is.Not.Null, "Temporary original AnimatorController asset must be created for restore tests.");
        }

        [OneTimeTearDown]
        public void AnimationFixtureTearDown()
        {
            if (!string.IsNullOrEmpty(_tempFolder) && AssetDatabase.IsValidFolder(_tempFolder))
            {
                AssetDatabase.DeleteAsset(_tempFolder);
            }

            AssetDatabase.Refresh();
            _tempFolder = null;
            OriginalController = null;
            _tempClipPaths.Clear();
            _extraLoaders.Clear();
            _extraRunners.Clear();
        }

        [SetUp]
        public void AnimationSetUp()
        {
            ActAnimationNode.ResetDiagnostics();
            Asset = ActAsset.CreateNew();
            Asset.tracks.Clear();

            // Default original animator state: non-null controller, disabled, root motion on, non-AlwaysAnimate culling.
            Animator = Target.AddComponent<Animator>();
            Animator.runtimeAnimatorController = OriginalController;
            Animator.enabled = false;
            Animator.applyRootMotion = true;
            Animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;

            // Real pooled EditorFallbackLoader: loads real Assets/... clip paths synchronously inside LoadAsync.
            Loader = AssetUtils.SpawnLoader();
            Runner.SetAssetLoader(Loader);
        }

        [TearDown]
        public void AnimationTearDown()
        {
            // Extra runners first, while the loaders they were injected with are still spawned.
            for (var i = 0; i < _extraRunners.Count; i++)
            {
                var runner = _extraRunners[i];
                if (runner == null)
                {
                    continue;
                }

                runner.Stop();
                runner.Dispose();
            }

            _extraRunners.Clear();

            if (Runner != null)
            {
                Runner.Stop();
                Runner.SetAssetLoader(null);
                Runner.SetLoaderFactory(null, null);
            }

            for (var i = 0; i < _extraLoaders.Count; i++)
            {
                var loader = _extraLoaders[i];
                if (loader != null && loader.spawned)
                {
                    AssetUtils.DeSpawnLoader(loader);
                }
            }

            _extraLoaders.Clear();

            // The base loader is injected (borrowed by Runner): TearDown owns returning it to the pool.
            if (Loader != null)
            {
                if (Loader.spawned)
                {
                    AssetUtils.DeSpawnLoader(Loader);
                }

                Loader = null;
            }

            // Per-test temporary clip assets: delete after all sessions/loaders have released them.
            for (var i = 0; i < _tempClipPaths.Count; i++)
            {
                var clipPath = _tempClipPaths[i];
                if (!string.IsNullOrEmpty(clipPath) && AssetDatabase.LoadMainAssetAtPath(clipPath) != null)
                {
                    AssetDatabase.DeleteAsset(clipPath);
                }
            }

            _tempClipPaths.Clear();

            if (Asset != null)
            {
                Undo.ClearUndo(Asset);
                if (EditorUtility.IsPersistent(Asset))
                {
                    AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(Asset));
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(Asset);
                }
            }

            Asset = null;
            Animator = null;
            ActAnimationNode.ResetDiagnostics();
        }

        // ---------------------------------------------------------------- 构造

        protected ActTrack AddTrack(params ActNode[] nodes)
        {
            var track = ActTrack.CreateDefault(Asset.tracks.Count + 1);
            track.nodes.AddRange(nodes);
            Asset.tracks.Add(track);
            return track;
        }

        protected ActAnimationNode Animation(string id, string assetPath, float start, float length, bool loop = false,
            float speed = 1f)
        {
            return new ActAnimationNode
            {
                id = id,
                clip = new AssetPath<AnimationClip> { assetPath = assetPath },
                loop = loop,
                speedMultiplier = speed,
                start = start,
                length = length
            };
        }

        // ---------------------------------------------------------------- 真实临时 AnimationClip 资产

        /// <summary>TempFolder 下给定文件名的工程路径（Assets/...）；尚未创建的地址也可用于缺失资源失败路径。</summary>
        protected string TempClipPath(string fileName)
        {
            return TempFolder + "/" + fileName;
        }

        /// <summary>
        /// 把线性 localPosition.x 0→endValue（自然时长 duration）的 AnimationClip 存为 TempFolder 下的临时 .anim 资产并
        /// 返回真实工程路径。EditorFallbackLoader 只按真实 Assets/... 路径同步 LoadAssetAtPath，所以节点 clip 必须指向它。
        /// </summary>
        protected string CreateTempClipPath(string fileName, float duration = 1f, float endValue = 10f,
            WrapMode wrapMode = WrapMode.ClampForever, string clipName = null)
        {
            var path = TempClipPath(fileName);
            if (AssetDatabase.LoadMainAssetAtPath(path) != null)
            {
                AssetDatabase.DeleteAsset(path);
            }

            var clip = AnimationTestClips.LinearPositionX(duration, endValue,
                clipName ?? Path.GetFileNameWithoutExtension(fileName), wrapMode);
            AssetDatabase.CreateAsset(clip, path);
            _tempClipPaths.Add(path);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var loaded = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            Assert.That(loaded, Is.Not.Null, "Temporary AnimationClip asset must load: " + path);
            Assert.That(loaded.length, Is.EqualTo(duration).Within(1e-3f),
                "Temporary clip natural duration must equal the requested duration (" + path + ").");
            if (loaded.wrapMode != wrapMode)
            {
                // Some import paths do not persist the wrap mode of a freshly created asset; keep the fixture's intent.
                loaded.wrapMode = wrapMode;
                EditorUtility.SetDirty(loaded);
                AssetDatabase.SaveAssetIfDirty(loaded);
            }

            return path;
        }

        /// <summary>读取已创建的临时 AnimationClip 资产（用于断言自然时长等）。</summary>
        protected AnimationClip LoadTempClip(string path)
        {
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            Assert.That(clip, Is.Not.Null, "Temporary AnimationClip asset must load: " + path);
            return clip;
        }

        /// <summary>创建只有一个 t=0 关键帧的零时长临时片段（自然时长 D=0）；用于 D=0 警告与安全采样测试。</summary>
        protected string CreateTempZeroLengthClip(string fileName, float value = 5f,
            string channel = AnimationTestClips.PositionXChannel)
        {
            var path = TempClipPath(fileName);
            if (AssetDatabase.LoadMainAssetAtPath(path) != null)
            {
                AssetDatabase.DeleteAsset(path);
            }

            var clip = new AnimationClip { name = Path.GetFileNameWithoutExtension(fileName) };
            clip.SetCurve(string.Empty, typeof(Transform), channel, new AnimationCurve(new Keyframe(0f, value)));
            AssetDatabase.CreateAsset(clip, path);
            _tempClipPaths.Add(path);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var loaded = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            Assert.That(loaded, Is.Not.Null, "Temporary zero-length AnimationClip asset must load: " + path);
            Assert.That(loaded.length, Is.EqualTo(0f).Within(1e-6f),
                "A single key at t=0 yields a zero-length asset clip.");
            return path;
        }

        /// <summary>TempFolder 下一个确定不存在（或不是 AnimationClip）的地址，供缺失资源失败路径使用。</summary>
        protected string MissingClipPath(string fileName = "Missing_Act07.anim")
        {
            var path = TempClipPath(fileName);
            if (AssetDatabase.LoadMainAssetAtPath(path) != null)
            {
                AssetDatabase.DeleteAsset(path);
            }

            return path;
        }

        // ---------------------------------------------------------------- 真实池化加载器

        /// <summary>额外借一个池化加载器（多 Runner 场景）；TearDown 在 Runner 停止后归还池。</summary>
        protected IAssetLoader SpawnTestLoader()
        {
            var loader = AssetUtils.SpawnLoader();
            _extraLoaders.Add(loader);
            return loader;
        }

        /// <summary>创建由基类跟踪的额外 Runner；TearDown 会先 Stop/Dispose 它再归还隔离的加载器。</summary>
        protected ActRunner NewTrackedRunner(string name, out GameObject go)
        {
            var runner = NewRunner(name, out go);
            _extraRunners.Add(runner);
            return runner;
        }

        /// <summary>
        /// 改用 Runner 自有加载器工厂（真实池化 EditorFallbackLoader）：每次 Play 创建/归还的加载器记录到 created/released，
        /// 归还时走 AssetUtils.DeSpawnLoader 回池；返回 created 列表供断言每会话恰好创建/归还一次。TearDown 会停止会话，
        /// 把仍活跃的自有加载器经同一 release 回调归还。
        /// </summary>
        protected List<IAssetLoader> UseOwnedLoaderFactory(out List<IAssetLoader> released)
        {
            Runner.SetAssetLoader(null);
            var created = new List<IAssetLoader>();
            released = new List<IAssetLoader>();
            var list = released;
            Runner.SetLoaderFactory(() =>
            {
                var loader = AssetUtils.SpawnLoader(nameof(ActRunner));
                created.Add(loader);
                return loader;
            }, loader =>
            {
                list.Add(loader);
                AssetUtils.DeSpawnLoader(loader);
            });
            return created;
        }

        // ---------------------------------------------------------------- 断言辅助

        protected void AssertAnimatorOriginal(string context = null)
        {
            Assert.That(Animator.runtimeAnimatorController, Is.SameAs(OriginalController), "Original controller restored. " + context);
            Assert.That(Animator.enabled, Is.False, "Original enabled (false) restored. " + context);
            Assert.That(Animator.applyRootMotion, Is.True, "Original applyRootMotion (true) restored. " + context);
            Assert.That(Animator.cullingMode, Is.EqualTo(AnimatorCullingMode.CullUpdateTransforms),
                "Original cullingMode restored. " + context);
        }

        protected void AssertAnimatorTakenOver(string context = null)
        {
            Assert.That(Animator.runtimeAnimatorController, Is.Null, "Animator controller is cleared while the node drives it. " + context);
            Assert.That(Animator.enabled, Is.True, "Animator is enabled while the node drives it. " + context);
            Assert.That(Animator.applyRootMotion, Is.False, "applyRootMotion disabled while the node drives it. " + context);
            Assert.That(Animator.cullingMode, Is.EqualTo(AnimatorCullingMode.AlwaysAnimate),
                "cullingMode AlwaysAnimate while the node drives it. " + context);
        }

        protected void AssertX(float expected, string context = null, float tolerance = 1e-3f)
        {
            Assert.That(Target.transform.localPosition.x, Is.EqualTo(expected).Within(tolerance),
                "Sampled localPosition.x" + (context == null ? string.Empty : " (" + context + ")"));
        }

        protected static void AssertXOf(GameObject target, float expected, string context = null, float tolerance = 1e-3f)
        {
            Assert.That(target.transform.localPosition.x, Is.EqualTo(expected).Within(tolerance),
                "Sampled localPosition.x" + (context == null ? string.Empty : " (" + context + ")"));
        }

        protected static string Describe(IReadOnlyList<ActProblem> problems)
        {
            var parts = new List<string>();
            for (var i = 0; i < problems.Count; i++)
            {
                var problem = problems[i];
                parts.Add((problem.IsError ? "Error" : "Warning") + " T" + problem.TrackIndex + " N" + problem.NodeIndex +
                          " [" + problem.NodeId + "]: " + problem.Message);
            }

            return string.Join(" | ", parts);
        }
    }
}
