using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Pool;
using Object = UnityEngine.Object;

namespace PowerCellStudio
{
    public partial class AssetsBundleManager
    {
        private AssetBundleIndex _bundleIndex;
        public AssetBundleIndex bundleIndex => _bundleIndex;
        // 计划加载的资源，key为BundleName，value为资源路径列表
        private LoadPlan _loadPlan;
        private LoadedCache<Object> _loadedAssets;
        private AssetLoadingHolder _loadingAssets;

        private IEnumerator InitPathMap()
        {
            initProcess = 0f;
            _bundleIndex = new AssetBundleIndex();
            yield return _bundleIndex.Init();
            initProcess = 1f;
        }

        public bool IsAssetLoading(string assetPath) => _loadingAssets.IsLoading(assetPath);

        public void DelAssetRef(string assetPath, int delCount = 1)
        {
            if (string.IsNullOrEmpty(assetPath) || delCount <= 0) return;
            if (_loadingAssets.IsLoading(assetPath))
            {
                if (!_loadingAssets.TryGetLoadingHandle(assetPath, out var handlerChain) || handlerChain == null)
                    return;
                var removeCount = Math.Min(delCount, handlerChain.Count);
                if (removeCount <= 0) return;
                var removedHandlers = ListPool<ILoaderYieldInstruction>.Get();
                for (var i = 0; i < removeCount; i++)
                {
                    var lastIndex = handlerChain.Count - 1;
                    var lastHandler = handlerChain[lastIndex];
                    handlerChain.RemoveAt(lastIndex);
                    if (lastHandler != null)
                        removedHandlers.Add(lastHandler);
                }
                if (handlerChain.Count == 0)
                {
                    _loadingAssets.RemoveLoading(assetPath);
                    var bundleName = _bundleIndex.GetBundleNameByAsset(assetPath);
                    if (!string.IsNullOrEmpty(bundleName))
                        _loadPlan.RemovePlan(bundleName, assetPath);
                }
                for (var i = 0; i < removedHandlers.Count; i++)
                {
                    removedHandlers[i]?.Fail();
                }
                ListPool<ILoaderYieldInstruction>.Release(removedHandlers);
                return;
            }
            
            if (!_loadedAssets.TryDelRef(assetPath, delCount, out _)) return;
            _loadedAssets.RemoveCache(assetPath);
            var owningBundleName = _bundleIndex.GetBundleNameByAsset(assetPath);
            if (!string.IsNullOrEmpty(owningBundleName))
                DelBundleRef(owningBundleName, 1);
        }

        public T LoadAsset<T>(string assetPath)
            where T : Object
        {
            if (_loadedAssets.TryGetCache(assetPath, out var cache))
            {
                if (cache is T cachedAsset && cachedAsset)
                {
                    _loadedAssets.AddRef(assetPath, 1);
                    return cachedAsset;
                }
                if (cache) return null;
                RemoveInvalidCache(assetPath);
            }

            var bundleName = _bundleIndex.GetBundleNameByAsset(assetPath);
            if (string.IsNullOrEmpty(bundleName)) 
                return null;
            if (!GetAssetBundle(bundleName, out var bundle))
                return null;
            AddBundleRef(bundleName, 1);

            T asset = null;
            if (AssetUtils.TryGetSubAssetName(assetPath, out var mainPath, out var subAssetName))
            {
                var assets = bundle.LoadAssetWithSubAssets<T>(mainPath);
                if (assets != null)
                {
                    foreach (var a in assets)
                    {
                        if (a == null || a.name != subAssetName || a is not T matched)
                            continue;
                        asset = matched;
                        break;
                    }
                }
            }
            else
            {
                asset = bundle.LoadAsset<T>(assetPath);
            }

            if (!asset)
            {
                DelBundleRef(bundleName, 1);
                return null;
            }
            _loadedAssets.AddCache(assetPath, asset, disposeRefLine);
            _loadedAssets.AddRef(assetPath, 1);
            return asset;
        }

        public void LoadAssetsFromBundleAsync<T>(string bundleName, OnLoadSuccess<IList<T>> onSuccess, OnLoadFailed onFail)
            where T : Object
        {
            if (string.IsNullOrEmpty(bundleName))
            {
                onFail?.Invoke();
                return;
            }
            var loadedBundle = GetUseableBundle(bundleName);
            if (loadedBundle)
            {
                AddBundleRef(bundleName, 1);
                LoadAllAssetsFromBundle(loadedBundle, bundleName, onSuccess, onFail);
                return;
            }
            Action<AssetBundle> onLoaded = bundle =>
            {
                if (!bundle)
                {
                    onFail?.Invoke();
                    return;
                }
                AddBundleRef(bundleName, 1);
                LoadAllAssetsFromBundle(bundle, bundleName, onSuccess, onFail);
            };
            _coroutineRunner.StartCoroutine(AsyncLoadAssetsBundleHandler(bundleName, onLoaded));
        }

        private void LoadAllAssetsFromBundle<T>(AssetBundle bundle, string bundleName, OnLoadSuccess<IList<T>> onSuccess, OnLoadFailed onFail)
            where T : Object
        {
            bundle.LoadAllAssetsAsync<T>().completed += operation =>
            {
                var assetRequest = operation as AssetBundleRequest;
                var assets = assetRequest?.allAssets;
                DelBundleRef(bundleName, 1);
                if (assets == null)
                {
                    onFail?.Invoke();
                    return;
                }
                var results = assets.OfType<T>().ToArray();
                onSuccess?.Invoke(results);
            };
        }

        public void PreloadAsset(string assetPath)
        {
            if (_loadedAssets.TryGetCache(assetPath, out var asset))
            {
                if (asset) return;
                RemoveInvalidCache(assetPath);
            }
            if (_loadingAssets.IsLoading(assetPath)) return;
            var bundleName = _bundleIndex.GetBundleNameByAsset(assetPath);
            if (string.IsNullOrEmpty(bundleName)) return;
            _loadPlan.AddPlan(bundleName, assetPath, typeof(Object));
            _loadingAssets.AddLoadingHandle(assetPath, null);
            GetAssetsBundleAsync(bundleName);
        }

        public void LoadAssetAsync<T>(string assetPath, LoaderYieldInstruction<T> loadAssetRequest)
            where T : Object
        {
            if (loadAssetRequest == null) return;
            if (_loadedAssets.TryGetCache(assetPath, out var asset))
            {
                if (asset is T cachedAsset && cachedAsset)
                {
                    _loadedAssets.AddRef(assetPath, 1);
                    loadAssetRequest.SetAsset(cachedAsset);
                    return;
                }
                if (asset)
                {
                    loadAssetRequest.SetAsset(null);
                    return;
                }
                RemoveInvalidCache(assetPath);
            }
#if UNITY_EDITOR
            if (LoadSampleCollector.instance != null)
            {
                var hashCode = loadAssetRequest.GetHashCode();
                LoadSampleCollector.instance.BeginLoad(assetPath, _bundleIndex.GetBundleNameByAsset(assetPath), hashCode);
                LoadSampleCollector.instance.SetLoadState(hashCode, LoadState.LoadingBundle);
                loadAssetRequest.OnLoadCompleted((_, _) =>
                {
                    LoadSampleCollector.instance?.SetLoadState(hashCode, LoadState.End);
                });
            }
#endif
            if (_loadingAssets.IsLoading(assetPath))
            {
                var loadingBundleName = _bundleIndex.GetBundleNameByAsset(assetPath);
                if (!string.IsNullOrEmpty(loadingBundleName))
                    _loadPlan.TryMergePlanType(loadingBundleName, assetPath, typeof(T));
                _loadingAssets.AddLoadingHandle(assetPath, loadAssetRequest);
                return;
            }
            var bundleName = _bundleIndex.GetBundleNameByAsset(assetPath);
            if (string.IsNullOrEmpty(bundleName))
            {
                loadAssetRequest.SetAsset(null);
                return;
            }
            _loadPlan.AddPlan(bundleName, assetPath, typeof(T));
            _loadingAssets.AddLoadingHandle(assetPath, loadAssetRequest);
            GetAssetsBundleAsync(bundleName);
        }

        private void GetAssetFromBundleAsync(AssetBundle bundle, string bundleName, string assetPath, Type assetType)
        {
            if (!bundle)
            {
                _loadingAssets.SetLoaded(assetPath, null);
                DelBundleRef(bundleName, 1);
                return;
            }
#if UNITY_EDITOR
            if (LoadSampleCollector.instance != null && _loadingAssets.TryGetLoadingHandle(assetPath, out var handlers))
            {
                for (var i = 0; i < handlers.Count; i++)
                {
                    var handler = handlers[i];
                    if (handler == null) continue;
                    LoadSampleCollector.instance.SetLoadState(handler.GetHashCode(), LoadState.LoadingAsset);
                }
            }
#endif
            if (AssetUtils.TryGetSubAssetName(assetPath, out var mainPath, out var subAssetName))
            {
                var assetRequest = bundle.LoadAssetWithSubAssetsAsync(mainPath, assetType);
                assetRequest.completed += operation =>
                {
                    var operationHandle = operation as AssetBundleRequest;
                    var assets = operationHandle?.allAssets;
                    if (assets == null)
                    {
                        FailAssetLoad(bundleName, assetPath);
                        return;
                    }
                    foreach (var a in assets)
                    {
                        if (a == null) continue;
                        if (a.name != subAssetName) continue;
                        if (!assetType.IsInstanceOfType(a)) continue;
                        CacheLoadedAsset(assetPath, a);
                        return;
                    }
                    FailAssetLoad(bundleName, assetPath);
                };
            }
            else
            {
                var assetRequest = bundle.LoadAssetAsync(assetPath, assetType);
                assetRequest.completed += operation =>
                {
                    var operationHandle = operation as AssetBundleRequest;
                    if (operationHandle == null || !operationHandle.asset)
                    {
                        FailAssetLoad(bundleName, assetPath);
                        return;
                    }
                    CacheLoadedAsset(assetPath, operationHandle.asset);
                };
            }
        }

        private void CacheLoadedAsset(string assetPath, Object asset)
        {
            _loadedAssets.AddCache(assetPath, asset, disposeRefLine);
            var refCount = _loadingAssets.SetLoaded(assetPath, asset);
            _loadedAssets.AddRef(assetPath, refCount);
        }

        private void FailAssetLoad(string bundleName, string assetPath)
        {
            _loadingAssets.SetLoaded(assetPath, null);
            DelBundleRef(bundleName, 1);
        }

        private void RemoveInvalidCache(string assetPath)
        {
            _loadedAssets.RemoveCache(assetPath);
            var bundleName = _bundleIndex?.GetBundleNameByAsset(assetPath);
            if (!string.IsNullOrEmpty(bundleName))
                DelBundleRef(bundleName, 1);
        }
    }
}
