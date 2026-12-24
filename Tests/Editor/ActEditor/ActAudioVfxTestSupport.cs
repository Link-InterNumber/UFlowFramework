using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Tests
{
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
    /// 08 音效 / 特效节点测试基类：每个测试一个临时目标 + Runner（关闭 AutoUpdate）、一个内存 ActAsset、一个通过
    /// <see cref="AssetUtils.SpawnLoader"/> 取得的池化 EditorFallbackLoader（EditMode 下按真实 Assets/... 路径同步加载）、
    /// 一个只读既有 AudioClip 资产与临时工程 Prefab 资产工厂。所有临时对象/资产在 TearDown/OneTimeTearDown 清理，
    /// 不改既存资源；显式注入的加载器在 TearDown 归还加载器池。
    /// </summary>
    public abstract class ActAudioVfxTestBase : ActRuntimeTestBase
    {
        private readonly List<UnityEngine.Object> _ownedObjects = new List<UnityEngine.Object>();
        private string _tempFolder;

        protected string TempFolder => _tempFolder;
        protected IAssetLoader Loader { get; private set; }
        protected ActAsset Asset { get; private set; }
        protected AudioClip ExistingClip { get; private set; }
        protected string ExistingClipPath { get; private set; }
        protected const string MissingAudioAssetPath = "Assets/__missing__/audio/missing.wav";
        protected const string MissingVfxAssetPath = "Assets/__missing__/vfx/missing.prefab";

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
            ExistingClip = FindExistingAudioClip();
            Assert.That(ExistingClip, Is.Not.Null, "08 音效测试需要一个既存 AudioClip 资产（只读，不修改）。");
            ExistingClipPath = AssetDatabase.GetAssetPath(ExistingClip);
            Loader = AssetUtils.SpawnLoader("Act08Tests");
            Assert.That(Loader, Is.Not.Null, "AssetUtils.SpawnLoader 必须返回池化加载器。");
            Assert.That(Loader.spawned, Is.True, "SpawnLoader 返回的加载器应已初始化。");
            Runner.SetAssetLoader(Loader);
        }

        [TearDown]
        public void AudioVfxTearDown()
        {
            if (Runner != null)
            {
                // 注入的加载器归测试所有：先让 Runner 释放会话（Release 地址），再由本基类归还加载器池。
                Runner.SetAssetLoader(null);
                Runner.Dispose();
            }

            if (Loader != null)
            {
                AssetUtils.DeSpawnLoader(Loader);
                Loader = null;
            }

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
            ExistingClip = null;
            ExistingClipPath = null;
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

        /// <summary>
        /// 内存特效 Prefab（根 + 每个粒子系统一个子对象，设置 main.duration / main.startDelay / playOnAwake / loop=false）。
        /// 用于 D 计算等纯逻辑，以及另存为临时工程 Prefab 资产前的源对象。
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

        /// <summary>把内存特效 Prefab 另存为临时工程 Prefab 资产（供真实加载器按路径加载或属性面板解析自然时长）。</summary>
        protected GameObject SavePrefabAsset(GameObject source, string fileName)
        {
            var path = TempFolder + "/" + fileName;
            var prefab = PrefabUtility.SaveAsPrefabAsset(source, path);
            Assert.That(prefab, Is.Not.Null, "Temporary prefab asset must save: " + path);
            return prefab;
        }

        /// <summary>把内存特效 Prefab 另存为临时工程 Prefab 资产并返回其真实 Assets/... 路径。</summary>
        protected string CreateVfxPrefabAsset(string fileName, params ParticleSpec[] particles)
        {
            var source = NewVfxPrefab(Path.GetFileNameWithoutExtension(fileName), particles);
            var prefab = SavePrefabAsset(source, fileName);
            var path = AssetDatabase.GetAssetPath(prefab);
            Assert.That(path, Is.Not.Empty, "Temporary prefab asset path must be valid: " + fileName);
            return path;
        }

        /// <summary>在工程中找一个既存 AudioClip（只读，用于真实加载与属性面板自然时长显示）；找不到返回 null。</summary>
        protected static AudioClip FindExistingAudioClip()
        {
            var guids = AssetDatabase.FindAssets("t:AudioClip", new[] { "Assets/Res/Audio" });
            if (guids == null || guids.Length == 0)
            {
                return null;
            }

            return AssetDatabase.LoadAssetAtPath<AudioClip>(AssetDatabase.GUIDToAssetPath(guids[0]));
        }

        // ---------------------------------------------------------------- 真实加载器观测

        /// <summary>当前注入的池化加载器仍在持有的已加载地址（排序后返回）。</summary>
        protected List<string> LoadedAddresses()
        {
            return LoadedAddressesOf(Loader);
        }

        /// <summary>指定加载器当前已加载的地址（排序后返回）；未初始化/已归还池的加载器视为空集合。</summary>
        protected static List<string> LoadedAddressesOf(IAssetLoader loader)
        {
            var result = new List<string>();
            if (loader == null || !loader.spawned)
            {
                return result;
            }

            foreach (var address in loader.GetAllLoadedAssets())
            {
                result.Add(address);
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }

        // ---------------------------------------------------------------- 断言辅助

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
