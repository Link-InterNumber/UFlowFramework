using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 08 音效 / 特效节点测试用可控假加载器（IAssetLoader 注入/工厂接缝）：同时支持 <see cref="AudioClip"/> 与
    /// <see cref="GameObject"/> 两种资源类型，记录 LoadAsync/Release 调用；默认挂起请求，测试可手动失败/迟到完成，
    /// 也支持 <see cref="AutoComplete"/>/<see cref="AutoFail"/>/<see cref="SyncCompleteWhen"/>/<see cref="ThrowOnLoad"/>。
    /// 与 07 的 <see cref="RecordingAssetLoader"/> 相互独立，不改 07 的 fake 行为。
    /// </summary>
    public sealed class RecordingMediaAssetLoader : IAssetLoader
    {
        public int index { get; set; } = 9808;
        public bool spawned { get; private set; }
        public string tag { get; set; }

        public int InitCalls { get; private set; }
        public int DeinitCalls { get; private set; }

        /// <summary>全部 T 版 LoadAsync 的地址（按调用顺序）。Every LoadAsync&lt;T&gt; address in call order.</summary>
        public readonly List<string> LoadAddresses = new List<string>();

        /// <summary>音效 / 特效 Prefab 加载请求，按发起顺序；含已完成/失败的请求。</summary>
        public readonly List<PendingMediaLoad> Loads = new List<PendingMediaLoad>();

        /// <summary>非 AudioClip/GameObject 类型的加载地址（当前节点不应产生）。Other typed loads.</summary>
        public readonly List<string> OtherLoads = new List<string>();

        /// <summary>每次 IAssetLoader.Release(address) 调用（含返回 false 的重复释放）。Every Release call.</summary>
        public readonly List<string> ReleaseCalls = new List<string>();

        /// <summary>Release 时确实移除了已加载地址的调用（一次加载只成功归还一次）。Release calls that removed an accepted address.</summary>
        public readonly List<string> ReleaseSuccesses = new List<string>();

        public AudioClip DefaultClip;
        public Func<string, AudioClip> ClipProvider;
        public GameObject DefaultPrefab;
        public Func<string, GameObject> PrefabProvider;
        public bool AutoComplete;
        public bool AutoFail;
        public Exception ThrowOnLoad;

        /// <summary>按地址选择“同步完成”（模拟真实加载器的缓存命中 / 已完成的 handle）。Per-address synchronous completion.</summary>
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

        public PendingMediaLoad LastLoad => Loads.Count == 0 ? null : Loads[Loads.Count - 1];

        public PendingMediaLoad FindPending(string address)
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

        public int CountLoadsOf(string address, Type assetType)
        {
            var count = 0;
            for (var i = 0; i < Loads.Count; i++)
            {
                var load = Loads[i];
                if (load.AssetType == assetType && string.Equals(load.Address, address, StringComparison.Ordinal))
                {
                    count++;
                }
            }

            return count;
        }

        public void LoadAsync<T>(string address, OnLoadSuccess<T> onSuccess, OnLoadFailed onFail = null)
            where T : UnityEngine.Object
        {
            LoadAddresses.Add(address);
            if (typeof(T) != typeof(AudioClip) && typeof(T) != typeof(GameObject))
            {
                OtherLoads.Add(address);
                return;
            }

            var load = new PendingMediaLoad
            {
                Address = address,
                AssetType = typeof(T),
                Owner = this,
                Success = asset => onSuccess?.Invoke((T)asset),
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
                if (typeof(T) == typeof(AudioClip))
                {
                    CompleteRequest(load, ClipProvider != null ? ClipProvider(address) : DefaultClip);
                }
                else
                {
                    CompleteRequest(load, PrefabProvider != null ? PrefabProvider(address) : DefaultPrefab);
                }
            }
        }

        internal void CompleteRequest(PendingMediaLoad load, UnityEngine.Object asset)
        {
            if (load == null || load.Completed || load.Failed)
            {
                return;
            }

            load.Completed = true;
            if (asset != null)
            {
                _loaded.Add(load.Address);
            }

            load.InvokeSuccess(asset);
        }

        internal void FailRequest(PendingMediaLoad load)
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

    /// <summary>一次音效/特效 Prefab 加载请求的句柄；可乱序完成/失败，也可在会话取消后迟到调用。</summary>
    public sealed class PendingMediaLoad
    {
        public string Address;
        public Type AssetType;
        public bool Completed { get; internal set; }
        public bool Failed { get; internal set; }

        internal RecordingMediaAssetLoader Owner;
        internal Action<UnityEngine.Object> Success;
        internal OnLoadFailed Failure;

        /// <summary>模拟加载成功（可传 null 验证空资源失败路径）。Complete with an asset (null simulates an empty asset).</summary>
        public void Complete(UnityEngine.Object asset = null)
        {
            Owner?.CompleteRequest(this, asset);
        }

        /// <summary>模拟加载失败回调。Invoke the loader's failure callback.</summary>
        public void Fail()
        {
            Owner?.FailRequest(this);
        }

        internal void InvokeSuccess(UnityEngine.Object asset)
        {
            Success?.Invoke(asset);
        }

        internal void InvokeFailure()
        {
            Failure?.Invoke();
        }
    }

    /// <summary>测试辅助扩展：对 <see cref="IReadOnlyList{T}"/> 形态的问题列表提供与 List&lt;ActProblem&gt; 一致的 FindAll（Runner.Problems 是只读列表）。</summary>
    public static class ActProblemReadOnlyExtensions
    {
        public static List<ActProblem> FindAll(this IReadOnlyList<ActProblem> problems, Predicate<ActProblem> match)
        {
            var result = new List<ActProblem>();
            if (problems == null || match == null)
            {
                return result;
            }

            for (var i = 0; i < problems.Count; i++)
            {
                if (match(problems[i]))
                {
                    result.Add(problems[i]);
                }
            }

            return result;
        }
    }

    /// <summary>
    /// 08 音效 / 特效节点测试基类：每个测试一个临时目标 + Runner（关闭 AutoUpdate）、一个内存 ActAsset、一个注入的
    /// 可控假加载器；另提供内存 AudioClip、内存 ParticleSystem Prefab、临时工程 Prefab 资产与音频样本资产路径。
    /// 所有临时对象/资产在 TearDown/OneTimeTearDown 清理，不改既存资源。
    /// </summary>
    public abstract class ActAudioVfxTestBase : ActRuntimeTestBase
    {
        private readonly List<UnityEngine.Object> _ownedObjects = new List<UnityEngine.Object>();
        private string _tempFolder;

        protected string TempFolder => _tempFolder;
        protected RecordingMediaAssetLoader Loader { get; private set; }
        protected ActAsset Asset { get; private set; }
        protected AudioClip DefaultClip { get; private set; }
        protected const int SampleRate = 44100;

        [OneTimeSetUp]
        public void AudioVfxFixtureSetUp()
        {
            _tempFolder = "Assets/__Act08Tests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_tempFolder));
        }

        [OneTimeTearDown]
        public void AudioVfxFixtureTearDown()
        {
            if (!string.IsNullOrEmpty(_tempFolder) && AssetDatabase.IsValidFolder(_tempFolder))
            {
                AssetDatabase.DeleteAsset(_tempFolder);
            }

            AssetDatabase.Refresh();
            _tempFolder = null;
        }

        [SetUp]
        public void AudioVfxSetUp()
        {
            ActAudioNode.ResetDiagnostics();
            ActVfxPrefabNode.ResetDiagnostics();
            Asset = ActAsset.CreateNew();
            Asset.tracks.Clear();
            Loader = new RecordingMediaAssetLoader { index = 9808 };
            Runner.SetAssetLoader(Loader);
            DefaultClip = NewClip(1.0f, "Act08_DefaultClip");
            Loader.DefaultClip = DefaultClip;
        }

        [TearDown]
        public void AudioVfxTearDown()
        {
            for (var i = _ownedObjects.Count - 1; i >= 0; i--)
            {
                if (_ownedObjects[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(_ownedObjects[i]);
                }
            }

            _ownedObjects.Clear();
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
            DefaultClip = null;
            ActAudioNode.ResetDiagnostics();
            ActVfxPrefabNode.ResetDiagnostics();
        }

        // ---------------------------------------------------------------- 构造

        protected ActTrack AddTrack(params ActNode[] nodes)
        {
            var track = ActTrack.CreateDefault(Asset.tracks.Count + 1);
            track.nodes.AddRange(nodes);
            Asset.tracks.Add(track);
            return track;
        }

        protected ActAudioNode Audio(string id, string assetPath, float start, float length, float volume = 1f, bool loop = false)
        {
            return new ActAudioNode
            {
                id = id,
                clip = new AssetPath<AudioClip> { assetPath = assetPath },
                volume = volume,
                loop = loop,
                start = start,
                length = length
            };
        }

        protected ActVfxPrefabNode Vfx(string id, string assetPath, float start, float length, float speed = 1f)
        {
            return new ActVfxPrefabNode
            {
                id = id,
                prefab = new AssetPath<GameObject> { assetPath = assetPath },
                speedMultiplier = speed,
                start = start,
                length = length
            };
        }

        /// <summary>内存 AudioClip：采样数 = 时长 × 44100，length 即为给定时长（约 1 秒等）。</summary>
        protected AudioClip NewClip(float seconds, string name)
        {
            var samples = Mathf.Max(1, Mathf.RoundToInt(seconds * SampleRate));
            var clip = AudioClip.Create(name, samples, 1, SampleRate, false);
            _ownedObjects.Add(clip);
            return clip;
        }

        /// <summary>
        /// 内存特效 Prefab（根 + 每个粒子系统一个子对象，设置 main.duration / main.startDelay / playOnAwake / loop=false）。
        /// 仅用于加载/D 计算/PlayMode 实例化（不是工程资产，故源对象不会出现在资产里）。
        /// </summary>
        protected GameObject NewVfxPrefab(string name, params ParticleSpec[] particles)
        {
            var root = new GameObject(name);
            _ownedObjects.Add(root);
            for (var i = 0; i < particles.Length; i++)
            {
                var child = new GameObject("Fx" + i + "_" + name);
                child.transform.SetParent(root.transform, false);
                var ps = child.AddComponent<ParticleSystem>();
                var main = ps.main;
                main.duration = particles[i].Duration;
                main.startDelay = particles[i].DelayConstant;
                main.loop = false;
                main.playOnAwake = particles[i].PlayOnAwake;
                main.startLifetime = 0.2f;
                main.startSpeed = 0.1f;
                main.maxParticles = 16;
                var emission = ps.emission;
                emission.enabled = true;
                emission.rateOverTime = 4f;
            }

            return root;
        }

        /// <summary>把内存特效 Prefab 另存为临时工程 Prefab 资产（供属性面板按 AssetDatabase 解析自然时长）。</summary>
        protected GameObject SavePrefabAsset(GameObject source, string fileName)
        {
            var path = TempFolder + "/" + fileName;
            var prefab = PrefabUtility.SaveAsPrefabAsset(source, path);
            Assert.That(prefab, Is.Not.Null, "Temporary prefab asset must save: " + path);
            return prefab;
        }

        /// <summary>在工程中找一个既存 AudioClip（只读，用于属性面板自然时长显示）；找不到返回 null。</summary>
        protected static AudioClip FindExistingAudioClip()
        {
            var guids = AssetDatabase.FindAssets("t:AudioClip", new[] { "Assets/Res/Audio" });
            if (guids == null || guids.Length == 0)
            {
                return null;
            }

            return AssetDatabase.LoadAssetAtPath<AudioClip>(AssetDatabase.GUIDToAssetPath(guids[0]));
        }

        // ---------------------------------------------------------------- 断言辅助

        protected void UseSyncClip(AudioClip clip)
        {
            Loader.AutoComplete = true;
            Loader.AutoFail = false;
            Loader.DefaultClip = clip;
            Loader.ClipProvider = null;
        }

        protected void UseSyncPrefab(GameObject prefab)
        {
            Loader.AutoComplete = true;
            Loader.AutoFail = false;
            Loader.DefaultPrefab = prefab;
            Loader.PrefabProvider = null;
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

        protected static string F(float value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>一个测试粒子系统的配置：自然时长贡献 = Duration + DelayConstant。</summary>
    public readonly struct ParticleSpec
    {
        public readonly float Duration;
        public readonly float DelayConstant;
        public readonly bool PlayOnAwake;

        public ParticleSpec(float duration, float delayConstant = 0f, bool playOnAwake = true)
        {
            Duration = duration;
            DelayConstant = delayConstant;
            PlayOnAwake = playOnAwake;
        }

        public float Natural => Duration + DelayConstant;
    }
}
