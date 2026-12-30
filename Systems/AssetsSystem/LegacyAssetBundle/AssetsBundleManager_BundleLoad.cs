using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Pool;

namespace PowerCellStudio
{
    public partial class AssetsBundleManager
    {
        public static string MainBundleName
        {
            get
            {
#if UNITY_EDITOR
                var folds = Directory.GetDirectories(Application.streamingAssetsPath);
                if (folds == null || folds.Length == 0) return "StreamingAssets";
                return Path.GetFileNameWithoutExtension(folds[0]);
#endif
                switch (Application.platform)
                {
                    case RuntimePlatform.OSXEditor:
                    case RuntimePlatform.OSXPlayer:
                        return "StandaloneOSX";
                    case RuntimePlatform.WindowsPlayer:
                    case RuntimePlatform.WindowsEditor:
                        return "StandaloneWindows";
                    case RuntimePlatform.IPhonePlayer:
                        return "iOS";
                    case RuntimePlatform.Android:
                        return "Android";
                    case RuntimePlatform.LinuxPlayer:
                    case RuntimePlatform.LinuxEditor:
                        return "StandaloneLinux";
                    case RuntimePlatform.WebGLPlayer:
                        return "WebGL";
                    case RuntimePlatform.PS4:
                        return "PS4";
                    case RuntimePlatform.tvOS:
                        return "tvOS";
                    case RuntimePlatform.Switch:
                        return "Switch";
                    case RuntimePlatform.GameCoreXboxSeries:
                        return "XboxSeries";
                    case RuntimePlatform.XboxOne:
                    case RuntimePlatform.GameCoreXboxOne:
                        return "XboxOne";
                    case RuntimePlatform.PS5:
                        return "PS5";
                    default:
                        return "AssetBundles";
                }
            }
        }

        public delegate void BundleLoadEvent(string bundleName, AssetBundle bundle);

        public event BundleLoadEvent onBundleLoaded;

        // 缓存已加载的Bundle，key为bundleName，value为Bundle和引用计数
        private LoadedCache<AssetBundle> _loadedBundles;
        // 正在加载的Bundle，key为bundleName，value为加载协程的YieldInstruction
        private BundleLoadingHolder _loadingBundles;
        
        #region BundleDependence
        // Bundle依赖关系管理
        private BundleDependenceMap _bundleDependenceMap;

        private string _bundleFoldName;
        private string GetBundlePath(string bundleName)
        {
            if (_remoteBundleIndexer.IsBundleRemote(bundleName))
                return Path.Combine(Application.persistentDataPath, _bundleFoldName, bundleName);
            return Path.Combine(Application.streamingAssetsPath, _bundleFoldName, bundleName);
        }

        private string[] GetBundleDependencies(string bundleName)
        {
            if (_bundleDependenceMap == null || string.IsNullOrEmpty(bundleName))
                return Array.Empty<string>();
            return _bundleDependenceMap.GetBundleDependencies(bundleName);
        }

        private IEnumerator GetBundleManifest()
        {
            var mainBundleName = MainBundleName;
            var path = GetBundlePath(mainBundleName);
            _loadingBundles.AddLoadingHandle(mainBundleName, null);
            AssetBundle bundle = null;
            if (Application.platform == RuntimePlatform.Android)
            {
                var webRequest = UnityWebRequestAssetBundle.GetAssetBundle(path);
                yield return webRequest.SendWebRequest();
                bundle = DownloadHandlerAssetBundle.GetContent(webRequest);
                webRequest.Dispose();
            }
            else
            {
                var loadedBundleRequest = AssetBundle.LoadFromFileAsync(path);
                yield return loadedBundleRequest;
                bundle = loadedBundleRequest.assetBundle;
            }
            _loadingBundles.SetLoaded(mainBundleName, bundle);
            if (!bundle)
            {
                AssetLogger.LogError($"MainBundle Name Error: {mainBundleName}");
                yield break;
            }
            var manifest = bundle.LoadAsset<AssetBundleManifest>("AssetBundleManifest");
            _bundleDependenceMap = new BundleDependenceMap(manifest);
            bundle.UnloadAsync(false);
        }

        #endregion

        private void OnBundleLoaded(string bundleName, AssetBundle loadedBundle)
        {
            if (!loadedBundle)
            {
                _loadingBundles.SetLoaded(bundleName, null);
                var path = GetBundlePath(bundleName);
                AssetLogger.LogError($"Bundle: {bundleName} Load Fail, path: {path}");
                FailLoadPlan(bundleName);
                return;
            }
            if (_loadedBundles.TryGetCache(bundleName, out var existingBundle) && existingBundle)
            {
                if (existingBundle != loadedBundle)
                {
                    _loadedBundles.RemoveCache(bundleName);
                    existingBundle.Unload(false);
                }
                else
                {
                    AssetLogger.LogError($"Bundle: {bundleName} already loaded with the same AssetBundle instance.");
                }
            }
            _loadedBundles.AddCache(bundleName, loadedBundle, disposeRefLine);
            RestoreBufferedBundleRef(bundleName);
            _loadingBundles.SetLoaded(bundleName, loadedBundle);
            TriggerLoadPlan(bundleName, loadedBundle);
            onBundleLoaded?.Invoke(bundleName, loadedBundle);
            MoveToRemovedIfUnused(bundleName, loadedBundle);
        }

        private void MoveToRemovedIfUnused(string bundleName, AssetBundle bundle)
        {
            if (!bundle) return;
            if (_loadedBundles.GetRefCount(bundleName) > 0) return;
            if (!_loadedBundles.TryGetCache(bundleName, out var cachedBundle) || !cachedBundle) return;
            _loadedBundles.RemoveCache(bundleName);
            _removedAssetHolder?.Push(bundleName, bundle, delayUnloadDuration);
        }

        private void ClearPlan(string bundleName, ref List<(string, Type)> removedPlan)
        {
            if (!_loadPlan.TryGetPlan(bundleName, out var planList) || planList == null || planList.Count == 0)
            {
                _loadPlan.ClearPlan(bundleName);
                return;
            }
            removedPlan?.AddRange(planList);
            _loadPlan.ClearPlan(bundleName);
        }

        private void TriggerLoadPlan(string bundleName, AssetBundle loadedBundle)
        {
            var entries = ListPool<(string, Type)>.Get();
            ClearPlan(bundleName, ref entries);
            var planCount = entries.Count;
            AddBundleRef(bundleName, planCount);
            for (var i = 0; i < entries.Count; i++)
            {
                var item = entries[i];
                GetAssetFromBundleAsync(loadedBundle, bundleName, item.Item1, item.Item2);
            }
            ListPool<(string, Type)>.Release(entries);
        }

        private void FailLoadPlan(string bundleName)
        {
            var entries = ListPool<(string, Type)>.Get();
            ClearPlan(bundleName, ref entries);
            for (var i = 0; i < entries.Count; i++)
            {
                _loadingAssets.SetLoaded(entries[i].Item1, null);
            }
            ListPool<(string, Type)>.Release(entries);
        }

        // 获取已加载的Bundle，会检查依赖，如果依赖的Bundle未加载，则返回null
        private AssetBundle GetUseableBundle(string bundleName)
        {
            if (!_loadedBundles.TryGetCache(bundleName, out var bundle) || !bundle)
                return null;
            return AreDependenciesLoaded(bundleName) ? bundle : null;
        }

        private bool AreDependenciesLoaded(string bundleName)
        {
            var dependencies = GetBundleDependencies(bundleName);
            for (var i = 0; i < dependencies.Length; i++)
            {
                var dependencyBundleName = dependencies[i];
                if (_loadedBundles.TryGetCache(dependencyBundleName, out var dependencyBundle) && dependencyBundle)
                    continue;
                if (!TryRecycleFromRemoved(dependencyBundleName, out _))
                    return false;
            }
            return true;
        }

        private bool TryRecycleFromRemoved(string bundleName, out AssetBundle bundle)
        {
            bundle = null;
            if (_removedAssetHolder == null || string.IsNullOrEmpty(bundleName))
                return false;
            if (!_removedAssetHolder.TryGetBundle(bundleName, out bundle) || !bundle)
                return false;
            _loadedBundles.AddCache(bundleName, bundle, disposeRefLine);
            RestoreBufferedBundleRef(bundleName);
            return true;
        }

        #region Async

        // 异步加载方案
        private void GetAssetsBundleAsync(string bundleName)
        {
            if (string.IsNullOrEmpty(bundleName)) return;
            var loadedBundle = GetUseableBundle(bundleName);
            if (loadedBundle)
            {
                TriggerLoadPlan(bundleName, loadedBundle);
                return;
            }
            _coroutineRunner.StartCoroutine(AsyncLoadAssetsBundleHandler(bundleName, null));
        }

        private IEnumerator AsyncLoadAssetsBundleHandler(string bundleName, Action<AssetBundle> onLoaded)
        {
            var dependencies = GetBundleDependencies(bundleName);
            yield return AsyncLoadMultipleAssetsBundle(dependencies);
            if (!AreDependenciesLoaded(bundleName))
            {
                var failedDependency = string.Empty;
                for (var i = 0; i < dependencies.Length; i++)
                {
                    if (!_loadedBundles.IsLoaded(dependencies[i]))
                    {
                        failedDependency = dependencies[i];
                        break;
                    }
                }
                AssetLogger.LogError($"Load Bundle [{bundleName}] Failed, because dependency bundle [{failedDependency}] load failed");
                FailLoadPlan(bundleName);
                if (_loadingBundles.IsLoading(bundleName))
                {
                    _loadingBundles.SetLoaded(bundleName, null);
                }
                onLoaded?.Invoke(null);
                yield break;
            }
            if (_loadedBundles.TryGetCache(bundleName, out var bundle) && bundle)
            {
                TriggerLoadPlan(bundleName, bundle);
                onLoaded?.Invoke(bundle);
                MoveToRemovedIfUnused(bundleName, bundle);
                yield break;
            }
            if (TryRecycleFromRemoved(bundleName, out bundle))
            {
                TriggerLoadPlan(bundleName, bundle);
                onLoaded?.Invoke(bundle);
                MoveToRemovedIfUnused(bundleName, bundle);
                yield break;
            }
            if (_loadingBundles.IsLoading(bundleName))
            {
                if (onLoaded != null)
                {
                    _loadingBundles.AddLoadingHandle(bundleName, (loadedBundle, _) => onLoaded(loadedBundle));
                }
                yield break;
            }
            _loadingBundles.AddLoadingHandle(bundleName, null);
            AsyncLoadSingleAssetsBundle(bundleName, onLoaded);
        }

        private IEnumerator AsyncLoadMultipleAssetsBundle(IEnumerable<string> bundleNames)
        {
            if (bundleNames == null) yield break;
            var waitList = ListPool<string>.Get();
            foreach (var bundleName in bundleNames)
            {
                if (string.IsNullOrEmpty(bundleName)) continue;
                if (_loadedBundles.TryGetCache(bundleName, out var cachedBundle) && cachedBundle) continue;
                if (TryRecycleFromRemoved(bundleName, out _)) continue;
                if (_loadingBundles.IsLoading(bundleName))
                {
                    waitList.Add(bundleName);
                    continue;
                }
                _loadingBundles.AddLoadingHandle(bundleName, null);
                waitList.Add(bundleName);
                AsyncLoadSingleAssetsBundle(bundleName, null);
            }
            while (waitList.Count > 0)
            {
                var anyLoading = false;
                for (var i = 0; i < waitList.Count; i++)
                {
                    if (_loadingBundles.IsLoading(waitList[i]))
                    {
                        anyLoading = true;
                        break;
                    }
                }
                if (!anyLoading) break;
                yield return null;
            }
            ListPool<string>.Release(waitList);
        }

        private void AsyncLoadSingleAssetsBundle(string bundleName, Action<AssetBundle> onLoaded)
        {
            var path = GetBundlePath(bundleName);
            if (Application.platform == RuntimePlatform.Android)
            {
                if (!_remoteBundleIndexer.IsBundleNeedLoadFromRemote(bundleName))
                {
                    var webRequest = UnityWebRequestAssetBundle.GetAssetBundle(path);
                    var operation = webRequest.SendWebRequest();
                    operation.completed += result =>
                    {
                        AssetBundle bundle = null;
                        if (webRequest.result == UnityWebRequest.Result.Success)
                        {
                            bundle = DownloadHandlerAssetBundle.GetContent(webRequest);
                        }
                        OnBundleLoaded(bundleName, bundle);
                        onLoaded?.Invoke(bundle);
                        webRequest.Dispose();
                    };
                    return;
                }
            }
            else if (File.Exists(path))
            {
                var abcr = AssetBundle.LoadFromFileAsync(path);
                abcr.completed += result =>
                {
                    var bundle = abcr.assetBundle;
                    OnBundleLoaded(bundleName, bundle);
                    onLoaded?.Invoke(bundle);
                };
                return;
            }
            _remoteBundleIndexer.LoadRemoteBundle($"{_bundleFoldName}/{bundleName}", result =>
            {
                if (!result)
                {
                    OnBundleLoaded(bundleName, null);
                    onLoaded?.Invoke(null);
                    return;
                }
                _remoteBundleIndexer.SaveRemoteManifest();
                AsyncLoadSingleAssetsBundle(bundleName, onLoaded);
            });
        }

        #endregion

        #region Sync

        private bool LoadBundleDependence(string bundleName)
        {
            var dependencies = GetBundleDependencies(bundleName);
            var result = true;
            for (var i = 0; i < dependencies.Length; i++)
            {
                var dependencyBundleName = dependencies[i];
                if (_loadedBundles.TryGetCache(dependencyBundleName, out var cachedBundle) && cachedBundle) continue;
                if (TryRecycleFromRemoved(dependencyBundleName, out _)) continue;
                if (_loadingBundles.IsLoading(dependencyBundleName))
                {
                    AssetLogger.LogWarning($"Bundle [{dependencyBundleName}] is loading, please wait");
                    result = false;
                    continue;
                }
                var bundle = LoadAssetBundle(dependencyBundleName);
                if (!bundle) result = false;
            }
            return result;
        }

        private AssetBundle LoadAssetBundle(string bundleName)
        {
            if (_loadedBundles.TryGetCache(bundleName, out var cachedBundle) && cachedBundle)
                return cachedBundle;
            if (TryRecycleFromRemoved(bundleName, out var recycledBundle))
                return recycledBundle;
            if (_loadingBundles.IsLoading(bundleName))
            {
                AssetLogger.LogWarning($"Bundle [{bundleName}] is loading, please wait");
                return null;
            }
            _loadingBundles.AddLoadingHandle(bundleName, null);
            var path = GetBundlePath(bundleName);
            AssetBundle loadedBundle = null;
            try
            {
                if (Application.platform == RuntimePlatform.Android)
                {
                    if (_remoteBundleIndexer.IsBundleRemote(bundleName))
                    {
                        loadedBundle = AssetBundle.LoadFromFile(path);
                    }
                    else
                    {
                        AssetLogger.LogError($"Bundle [{bundleName}] does not exit in Application.persistentDataPath!\nUse GetAssetsBundleAsync() to load it.");
                    }
                }
                else
                {
                    loadedBundle = AssetBundle.LoadFromFile(path);
                }
            }
            catch (Exception e)
            {
                loadedBundle = null;
                AssetLogger.LogError($"Bundle [{bundleName}] do not exist on local");
                Debug.LogError(e);
            }
            OnBundleLoaded(bundleName, loadedBundle);
            return loadedBundle;
        }
        
        // 同步加载方案
        private bool GetAssetBundle(string bundleName, out AssetBundle loadedBundle)
        {
            loadedBundle = null;
            if (!LoadBundleDependence(bundleName))
                return false;
            loadedBundle = GetUseableBundle(bundleName);
            if (loadedBundle)
                return true;
            loadedBundle = LoadAssetBundle(bundleName);
            return loadedBundle;
        }

        #endregion
    }
}
