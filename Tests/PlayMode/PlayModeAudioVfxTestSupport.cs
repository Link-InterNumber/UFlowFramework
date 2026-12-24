using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEngine;
using UnityEngine.TestTools;

namespace PowerCellStudio.Tests.PlayMode
{
    /// <summary>PlayMode 测试辅助：对只读问题列表提供 FindAll（与 List&lt;ActProblem&gt; 一致的便捷过滤，不改产品代码）。</summary>
    public static class PlayModeActProblemExtensions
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
    /// PlayMode 测试用可控假加载器（IAssetLoader）：支持 <see cref="AudioClip"/> 与 <see cref="GameObject"/>（特效 Prefab），
    /// 记录 LoadAsync/Release 调用；可挂起请求后手动完成/失败，也可同步自动完成/失败或抛异常。
    /// 供 08 音效/特效 PlayMode 测试与后续 09/11 复用（同一程序集内）。
    /// </summary>
    public sealed class PlayModeFakeAssetLoader : IAssetLoader
    {
        public int index { get; set; } = 9818;
        public bool spawned { get; private set; }
        public string tag { get; set; }

        public int InitCalls { get; private set; }
        public int DeinitCalls { get; private set; }

        public readonly List<string> LoadAddresses = new List<string>();
        public readonly List<PlayModePendingLoad> Loads = new List<PlayModePendingLoad>();
        public readonly List<string> OtherLoads = new List<string>();
        public readonly List<string> ReleaseCalls = new List<string>();
        public readonly List<string> ReleaseSuccesses = new List<string>();

        public AudioClip DefaultClip;
        public Func<string, AudioClip> ClipProvider;
        public GameObject DefaultPrefab;
        public Func<string, GameObject> PrefabProvider;
        public bool AutoComplete;
        public bool AutoFail;
        public Exception ThrowOnLoad;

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

        public void LoadAsync<T>(string address, OnLoadSuccess<T> onSuccess, OnLoadFailed onFail = null)
            where T : UnityEngine.Object
        {
            LoadAddresses.Add(address);
            if (typeof(T) != typeof(AudioClip) && typeof(T) != typeof(GameObject))
            {
                OtherLoads.Add(address);
                return;
            }

            var load = new PlayModePendingLoad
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
            else if (AutoComplete)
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

        internal void CompleteRequest(PlayModePendingLoad load, UnityEngine.Object asset)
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

        internal void FailRequest(PlayModePendingLoad load)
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

    /// <summary>一次 PlayMode 假加载请求的句柄；可乱序完成/失败，也可在会话取消后迟到调用。</summary>
    public sealed class PlayModePendingLoad
    {
        public string Address;
        public Type AssetType;
        public bool Completed { get; internal set; }
        public bool Failed { get; internal set; }

        internal PlayModeFakeAssetLoader Owner;
        internal Action<UnityEngine.Object> Success;
        internal OnLoadFailed Failure;

        public void Complete(UnityEngine.Object asset = null)
        {
            Owner?.CompleteRequest(this, asset);
        }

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

    /// <summary>PlayMode 测试用粒子系统配置：自然时长贡献 = Duration + DelayConstant。</summary>
    public readonly struct PlayModeParticleSpec
    {
        public readonly float Duration;
        public readonly float DelayConstant;
        public readonly bool PlayOnAwake;

        public PlayModeParticleSpec(float duration, float delayConstant = 0f, bool playOnAwake = true)
        {
            Duration = duration;
            DelayConstant = delayConstant;
            PlayOnAwake = playOnAwake;
        }
    }

    /// <summary>
    /// 08 音效 / 特效节点 PlayMode 测试基类：每个测试一个真实场景目标 GameObject（带 ActRunner，AutoUpdate 默认关闭）、
    /// 内存 ActAsset、注入的假加载器；提供内存 AudioClip / ParticleSystem Prefab 构造与 PlayMode 清理。
    /// 所有临时对象在 UnityTearDown 销毁并等待一帧，不把测试垃圾留在场景/工程里。
    /// </summary>
    public abstract class PlayModeAudioVfxTestBase
    {
        protected const int SampleRate = 44100;
        private readonly List<UnityEngine.Object> _owned = new List<UnityEngine.Object>();

        protected GameObject Target { get; private set; }
        protected ActRunner Runner { get; private set; }
        protected ActAsset Asset { get; private set; }
        protected PlayModeFakeAssetLoader Loader { get; private set; }

        [UnitySetUp]
        public IEnumerator BaseSetUp()
        {
            Time.timeScale = 1f;
            ActAudioNode.ResetDiagnostics();
            ActVfxPrefabNode.ResetDiagnostics();
            Target = new GameObject("Act08PM_Target");
            Target.transform.position = new Vector3(1.5f, 2f, -0.5f);
            Target.transform.rotation = Quaternion.Euler(10f, 20f, 30f);
            Runner = Target.AddComponent<ActRunner>();
            Runner.AutoUpdate = false;
            Asset = ActAsset.CreateNew();
            Asset.tracks.Clear();
            Loader = new PlayModeFakeAssetLoader { index = 9818 };
            Runner.SetAssetLoader(Loader);
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator BaseTearDown()
        {
            if (Runner != null)
            {
                Runner.Dispose();
            }

            if (Target != null)
            {
                UnityEngine.Object.Destroy(Target);
            }

            for (var i = _owned.Count - 1; i >= 0; i--)
            {
                if (_owned[i] != null)
                {
                    UnityEngine.Object.Destroy(_owned[i]);
                }
            }

            _owned.Clear();
            if (Asset != null)
            {
                UnityEngine.Object.Destroy(Asset);
            }

            yield return null;
            yield return null;
            ActAudioNode.ResetDiagnostics();
            ActVfxPrefabNode.ResetDiagnostics();
            Target = null;
            Runner = null;
            Asset = null;
            Loader = null;
            Time.timeScale = 1f;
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

        /// <summary>把一个由测试直接创建的对象纳入 BaseTearDown 清理列表。Track an object for teardown cleanup.</summary>
        protected T Track<T>(T obj) where T : UnityEngine.Object
        {
            _owned.Add(obj);
            return obj;
        }

        protected AudioClip NewClip(float seconds, string name)
        {
            var samples = Mathf.Max(1, Mathf.RoundToInt(seconds * SampleRate));
            var clip = AudioClip.Create(name, samples, 1, SampleRate, false);
            _owned.Add(clip);
            return clip;
        }

        protected GameObject NewVfxPrefab(string name, params PlayModeParticleSpec[] particles)
        {
            var root = new GameObject(name);
            _owned.Add(root);
            for (var i = 0; i < particles.Length; i++)
            {
                var child = new GameObject("Fx" + i + "_" + name);
                child.transform.SetParent(root.transform, false);
                var ps = child.AddComponent<ParticleSystem>();
                var main = ps.main;
                // PlayMode 里 ParticleSystem 默认 playOnAwake 会立刻开始播放；Unity 禁止对正在播放的系统设置 duration。
                // 先关掉 playOnAwake 并完全停止，再配置 duration/startDelay 等，最后按需重新 Play。
                main.playOnAwake = false;
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                main.duration = particles[i].Duration;
                main.startDelay = particles[i].DelayConstant;
                main.loop = false;
                main.startLifetime = 0.25f;
                main.startSpeed = 0.1f;
                main.maxParticles = 32;
                var emission = ps.emission;
                emission.enabled = true;
                emission.rateOverTime = 8f;
                main.playOnAwake = particles[i].PlayOnAwake;
                if (particles[i].PlayOnAwake)
                {
                    ps.Play();
                }
            }

            return root;
        }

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

        // ---------------------------------------------------------------- 查询辅助

        protected AudioSource[] AudioSources()
        {
            return Target == null ? Array.Empty<AudioSource>() : Target.GetComponentsInChildren<AudioSource>(true);
        }

        /// <summary>目标下由本节点创建的实例（名字含 "(ActVfx "）。Instances created by a VFX node.</summary>
        protected List<GameObject> VfxInstances()
        {
            var result = new List<GameObject>();
            if (Target == null)
            {
                return result;
            }

            for (var i = 0; i < Target.transform.childCount; i++)
            {
                var child = Target.transform.GetChild(i);
                if (child != null && child.name.Contains("(ActVfx "))
                {
                    result.Add(child.gameObject);
                }
            }

            return result;
        }

        protected static string F(float value, int decimals = 4)
        {
            return value.ToString("0." + new string('#', decimals), CultureInfo.InvariantCulture);
        }

        protected static void WriteEvidence(string fileName, string content)
        {
            TestContext.Progress.WriteLine("[ACT08 EVIDENCE] " + fileName);
            TestContext.Progress.WriteLine(content);
            try
            {
                var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                var dir = Path.Combine(projectRoot, ".scratch", "act-editor-rebuild", "evidence");
                if (Directory.Exists(dir))
                {
                    File.WriteAllText(Path.Combine(dir, fileName), content);
                }
            }
            catch (Exception exception)
            {
                TestContext.Progress.WriteLine("[ACT08 EVIDENCE] file write skipped: " + exception.Message);
            }
        }
    }
}
