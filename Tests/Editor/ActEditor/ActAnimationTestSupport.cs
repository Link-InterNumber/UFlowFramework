using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 07 动画节点测试用可控假加载器（IAssetLoader 注入/工厂接缝）：记录 LoadAsync/Release 调用，
    /// 默认挂起请求，测试用 <see cref="PendingAnimationLoad.Complete"/>/<see cref="PendingAnimationLoad.Fail"/>
    /// 手动完成/失败（可乱序、可迟到），也支持同步完成/失败（<see cref="AutoComplete"/>/<see cref="AutoFail"/>）
    /// 与 <see cref="ThrowOnLoad"/> 同步抛异常。
    /// </summary>
    public sealed class RecordingAssetLoader : IAssetLoader
    {
        public int index { get; set; } = 9800;
        public bool spawned { get; private set; }
        public string tag { get; set; }

        public int InitCalls { get; private set; }
        public int DeinitCalls { get; private set; }

        /// <summary>全部 T 版 LoadAsync 的地址（按调用顺序）。Every LoadAsync&lt;T&gt; address in call order.</summary>
        public readonly List<string> LoadAddresses = new List<string>();

        /// <summary>动画片段（AnimationClip）加载请求，按发起顺序；含已完成/失败的请求。</summary>
        public readonly List<PendingAnimationLoad> Loads = new List<PendingAnimationLoad>();

        /// <summary>非 AnimationClip 类型的加载地址（当前节点不应产生）。Non-animation loads.</summary>
        public readonly List<string> OtherLoads = new List<string>();

        /// <summary>每次 IAssetLoader.Release(address) 调用（含返回 false 的重复释放）。Every Release call.</summary>
        public readonly List<string> ReleaseCalls = new List<string>();

        /// <summary>Release 时确实移除了已加载地址的调用（一次加载只成功归还一次）。Release calls that removed an accepted address.</summary>
        public readonly List<string> ReleaseSuccesses = new List<string>();

        public AnimationClip DefaultClip;
        public Func<string, AnimationClip> ClipProvider;
        public bool AutoComplete;
        public bool AutoFail;
        public Exception ThrowOnLoad;

        /// <summary>
        /// 按地址选择“同步完成”（模拟真实加载器的缓存命中 / 已完成的 handle）：返回 true 的地址在
        /// <see cref="LoadAsync{T}"/> 内同步调用 onSuccess；其余地址保持 pending，由测试手动完成。
        /// 与 <see cref="AutoComplete"/>/<see cref="AutoFail"/> 独立（二者为全局开关）。
        /// Per-address synchronous completion predicate (simulates a real loader cache hit).
        /// </summary>
        public Func<string, bool> SyncCompleteWhen;

        private readonly List<string> _loaded = new List<string>();

        public void Init()
        {
            spawned = true;
            InitCalls++;
        }

        public void Deinit()
        {
            spawned = false;
            DeinitCalls++;
        }

        public bool Release(string address)
        {
            ReleaseCalls.Add(address);
            if (_loaded.Remove(address))
            {
                ReleaseSuccesses.Add(address);
                return true;
            }

            return false;
        }

        public bool IsLoading(string address)
        {
            for (var i = 0; i < Loads.Count; i++)
            {
                var load = Loads[i];
                if (!load.Completed && !load.Failed && string.Equals(load.Address, address, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        public bool IsAnyLoading()
        {
            for (var i = 0; i < Loads.Count; i++)
            {
                var load = Loads[i];
                if (!load.Completed && !load.Failed)
                {
                    return true;
                }
            }

            return false;
        }

        public int PendingCount
        {
            get
            {
                var count = 0;
                for (var i = 0; i < Loads.Count; i++)
                {
                    var load = Loads[i];
                    if (!load.Completed && !load.Failed)
                    {
                        count++;
                    }
                }

                return count;
            }
        }

        public PendingAnimationLoad LastLoad => Loads.Count == 0 ? null : Loads[Loads.Count - 1];

        public PendingAnimationLoad FindPending(string address)
        {
            for (var i = 0; i < Loads.Count; i++)
            {
                var load = Loads[i];
                if (!load.Completed && !load.Failed && string.Equals(load.Address, address, StringComparison.Ordinal))
                {
                    return load;
                }
            }

            return null;
        }

        public void LoadAsync<T>(string address, OnLoadSuccess<T> onSuccess, OnLoadFailed onFail = null)
            where T : UnityEngine.Object
        {
            LoadAddresses.Add(address);
            if (typeof(T) != typeof(AnimationClip))
            {
                OtherLoads.Add(address);
                return;
            }

            var load = new PendingAnimationLoad
            {
                Address = address,
                Owner = this,
                Success = clip => onSuccess?.Invoke((T)(object)clip),
                Failure = onFail
            };
            Loads.Add(load);

            if (ThrowOnLoad != null)
            {
                var exception = ThrowOnLoad;
                ThrowOnLoad = null;
                throw exception;
            }

            if (AutoFail)
            {
                FailRequest(load);
            }
            else if (AutoComplete || (SyncCompleteWhen != null && SyncCompleteWhen(address)))
            {
                CompleteRequest(load, ClipProvider != null ? ClipProvider(address) : DefaultClip);
            }
        }

        internal void CompleteRequest(PendingAnimationLoad load, AnimationClip clip)
        {
            if (load == null || load.Completed || load.Failed)
            {
                return;
            }

            load.Completed = true;
            if (clip != null)
            {
                _loaded.Add(load.Address);
            }

            load.InvokeSuccess(clip);
        }

        internal void FailRequest(PendingAnimationLoad load)
        {
            if (load == null || load.Completed || load.Failed)
            {
                return;
            }

            load.Failed = true;
            load.InvokeFailure();
        }

#if !UNITY_WEBGL
        public Task<T> LoadTask<T>(string address) where T : UnityEngine.Object => Task.FromResult<T>(null);
#endif

        public LoaderYieldInstruction<T> LoadAsYieldInstruction<T>(string address) where T : UnityEngine.Object => null;

        public void AsyncLoadNInstantiate(string address, OnLoadSuccess<GameObject> onSuccess, OnLoadFailed onFail = null)
        {
            OtherLoads.Add(address);
        }

        public void AsyncLoadNInstantiate(string address, Transform parent, OnLoadSuccess<GameObject> onSuccess,
            OnLoadFailed onFail = null)
        {
            OtherLoads.Add(address);
        }

        public void LoadAllAsync<T>(string label, OnLoadSuccess<IList<T>> onSuccess, OnLoadFailed onFail = null)
            where T : UnityEngine.Object
        {
            OtherLoads.Add(label);
        }

#if UNITY_EDITOR
        public IEnumerable<string> GetAllLoadedAssets()
        {
            return new List<string>(_loaded);
        }
#endif
    }

    /// <summary>一次动画片段加载请求的句柄；可乱序完成/失败，也可在会话取消后迟到调用。</summary>
    public sealed class PendingAnimationLoad
    {
        public string Address;
        public bool Completed { get; internal set; }
        public bool Failed { get; internal set; }

        internal RecordingAssetLoader Owner;
        internal Action<AnimationClip> Success;
        internal OnLoadFailed Failure;

        /// <summary>模拟加载成功（可传 null 验证空资源失败路径）。Complete with a clip (null simulates an empty asset).</summary>
        public void Complete(AnimationClip clip = null)
        {
            Owner?.CompleteRequest(this, clip);
        }

        /// <summary>模拟加载失败回调。Invoke the loader's failure callback.</summary>
        public void Fail()
        {
            Owner?.FailRequest(this);
        }

        internal void InvokeSuccess(AnimationClip clip)
        {
            Success?.Invoke(clip);
        }

        internal void InvokeFailure()
        {
            Failure?.Invoke();
        }
    }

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
    /// 可在测试里改 enabled/applyRootMotion/cullingMode），一个内存 ActAsset，一个注入的可控假加载器。
    /// 临时 controller 资产在 OneTimeTearDown 删除；不改任何既有 Animator Controller 资产。
    /// </summary>
    public abstract class ActAnimationTestBase : ActRuntimeTestBase
    {
        private string _tempFolder;

        protected string TempFolder => _tempFolder;
        protected RuntimeAnimatorController OriginalController { get; private set; }
        protected Animator Animator { get; private set; }
        protected RecordingAssetLoader Loader { get; private set; }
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

            Loader = new RecordingAssetLoader { index = 9800 };
            Runner.SetAssetLoader(Loader);
        }

        [TearDown]
        public void AnimationTearDown()
        {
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
            Loader = null;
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

        /// <summary>让注入的假加载器同步完成所有请求（返回同一个 clip）。</summary>
        protected void UseSyncClip(AnimationClip clip)
        {
            Loader.AutoComplete = true;
            Loader.AutoFail = false;
            Loader.DefaultClip = clip;
            Loader.ClipProvider = null;
        }

        /// <summary>让注入的假加载器同步完成所有请求，并按地址返回不同 clip。</summary>
        protected void UseSyncClips(Func<string, AnimationClip> provider)
        {
            Loader.AutoComplete = true;
            Loader.AutoFail = false;
            Loader.ClipProvider = provider;
        }

        /// <summary>改用 Runner 自有加载器工厂（fake 创建/归还接缝），返回创建记录；归还记录写入 released。</summary>
        protected List<RecordingAssetLoader> UseOwnedLoaderFactory(out List<RecordingAssetLoader> released,
            bool autoComplete = false, AnimationClip defaultClip = null, bool autoFail = false)
        {
            Runner.SetAssetLoader(null);
            var created = new List<RecordingAssetLoader>();
            released = new List<RecordingAssetLoader>();
            var list = released;
            Runner.SetLoaderFactory(() =>
            {
                var loader = new RecordingAssetLoader
                {
                    index = 9900 + created.Count,
                    AutoComplete = autoComplete,
                    AutoFail = autoFail,
                    DefaultClip = defaultClip
                };
                created.Add(loader);
                return loader;
            }, loader => list.Add((RecordingAssetLoader)loader));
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
