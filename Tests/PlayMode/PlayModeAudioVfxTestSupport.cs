using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using NUnit.Framework;
using PowerCellStudio.Act;
#if UNITY_EDITOR
using UnityEditor;
#endif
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

#if UNITY_EDITOR
    /// <summary>
    /// 08 音效 / 特效节点 PlayMode 测试基类：每个测试一个真实场景目标 GameObject（带 ActRunner，AutoUpdate 默认关闭）、
    /// 内存 ActAsset，以及由 <see cref="AssetUtils.SpawnLoader"/> 创建并注入给 Runner 的真实框架加载器
    /// （Editor PlayMode 下为 <c>EditorFallbackLoader</c>，按真实 <c>Assets/...</c> 路径从 AssetDatabase 同步加载）。
    /// 测试使用工程既存 AudioClip 资产与临时 Prefab 资产（<see cref="PrefabUtility.SaveAsPrefabAsset"/>）；
    /// 注入的加载器归测试所有，在 UnityTearDown 经 <see cref="AssetUtils.DeSpawnLoader"/> 归还。
    /// 所有临时对象/资产在清理阶段销毁，不把测试垃圾留在场景/工程里。
    /// </summary>
    public abstract class PlayModeAudioVfxTestBase
    {
        protected const int SampleRate = 44100;

        /// <summary>工程中真实存在的短音频片段；EditorFallbackLoader 以真实 Assets/... 路径同步加载它。</summary>
        protected const string AudioAssetPath = "Assets/Res/Audio/Button.wav";

        private readonly List<UnityEngine.Object> _owned = new List<UnityEngine.Object>();
        private string _tempFolder;

        protected GameObject Target { get; private set; }
        protected ActRunner Runner { get; private set; }
        protected ActAsset Asset { get; private set; }
        protected IAssetLoader Loader { get; private set; }

        /// <summary>基础真实音频资产（与节点经加载器拿到的为同一资产实例），用于断言播放中的 clip。</summary>
        protected AudioClip AudioAsset { get; private set; }

        /// <summary>本测试保存临时 Prefab 资产的工程目录（首次访问时创建，UnityTearDown 整体删除）。</summary>
        protected string TempFolder
        {
            get
            {
                if (_tempFolder == null)
                {
                    _tempFolder = "Assets/__Act08PlayMode_" + Guid.NewGuid().ToString("N");
                    AssetDatabase.CreateFolder("Assets", Path.GetFileName(_tempFolder));
                    Assert.That(AssetDatabase.IsValidFolder(_tempFolder), Is.True, "临时资产目录应创建成功：" + _tempFolder);
                }

                return _tempFolder;
            }
        }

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
            // 真实框架加载器：Editor PlayMode 下 AssetUtils 返回池化的 EditorFallbackLoader（按真实 Assets/... 路径同步加载）。
            // 注入的加载器归测试所有：Runner 只借用、绝不归还，因此 TearDown 里必须显式 AssetUtils.DeSpawnLoader。
            Loader = AssetUtils.SpawnLoader("PlayModeAudioVfx");
            Runner.SetAssetLoader(Loader);
            AudioAsset = AssetDatabase.LoadAssetAtPath<AudioClip>(AudioAssetPath);
            Assert.That(AudioAsset, Is.Not.Null, "工程中应存在真实 AudioClip 资产：" + AudioAssetPath);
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

            if (Loader != null && Loader.spawned)
            {
                // 注入的加载器不归 Runner 归还：这里显式归还给 AssetLoaderPool（释放其已加载地址表并回收实例）。
                AssetUtils.DeSpawnLoader(Loader);
            }

            if (!string.IsNullOrEmpty(_tempFolder) && AssetDatabase.IsValidFolder(_tempFolder))
            {
                AssetDatabase.DeleteAsset(_tempFolder);
            }

            _tempFolder = null;
            yield return null;
            yield return null;
            ActAudioNode.ResetDiagnostics();
            ActVfxPrefabNode.ResetDiagnostics();
            Target = null;
            Runner = null;
            Asset = null;
            Loader = null;
            AudioAsset = null;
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

        /// <summary>运行时 AudioClip（用于目标上“用户原有声音”等不经过节点的场景；节点加载的 clip 必须是真实工程资产）。</summary>
        protected AudioClip NewClip(float seconds, string name)
        {
            var samples = Mathf.Max(1, Mathf.RoundToInt(seconds * SampleRate));
            var clip = AudioClip.Create(name, samples, 1, SampleRate, false);
            _owned.Add(clip);
            return clip;
        }

        /// <summary>
        /// 内存 VFX 源对象（根 + 每个粒子系统一个子对象，设置 main.duration / main.startDelay / playOnAwake / loop=false）。
        /// 仅作为保存临时 Prefab 资产的源；节点加载的是保存后的真实 Prefab 资产。
        /// </summary>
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
                // 先关掉 playOnAwake 并完全停止，再配置 duration/startDelay 等；playOnAwake 会随 Prefab 资产保存，
                // 克隆实例在激活时自行开始播放（源对象本身不参与播放）。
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
            }

            return root;
        }

        /// <summary>把内存源对象保存为临时 Prefab 资产（真实 .prefab 文件，可由 EditorFallbackLoader 按 Assets/... 路径加载）。</summary>
        protected string SaveVfxPrefab(GameObject source, string fileName)
        {
            Assert.That(source, Is.Not.Null, "需要有可保存的 VFX 源对象。");
            var path = TempFolder + "/" + fileName + ".prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(source, path);
            Assert.That(prefab, Is.Not.Null, "临时 VFX Prefab 资产应保存成功：" + path);
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(path), Is.Not.Null, "临时 VFX Prefab 应可按路径加载：" + path);
            return path;
        }

        /// <summary>用一组粒子配置直接创建临时 Prefab 资产并返回其真实 Assets/... 路径（根对象名 = name）。</summary>
        protected string CreateVfxPrefabAsset(string name, params PlayModeParticleSpec[] particles)
        {
            return SaveVfxPrefab(NewVfxPrefab(name, particles), name);
        }

        /// <summary>按路径读取真实 Prefab 资产（用于断言源资产未被实例/运行期改写）。</summary>
        protected static GameObject LoadPrefabAsset(string path)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(prefab, Is.Not.Null, "工程量应存在 Prefab 资产：" + path);
            return prefab;
        }

        // ---------------------------------------------------------------- 查询辅助

        /// <summary>注入加载器当前登记为已加载的地址（EditorFallbackLoader.GetAllLoadedAssets；Release 成功后移除）。</summary>
        protected List<string> LoadedAddresses()
        {
            return new List<string>(Loader.GetAllLoadedAssets());
        }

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
#endif
}
