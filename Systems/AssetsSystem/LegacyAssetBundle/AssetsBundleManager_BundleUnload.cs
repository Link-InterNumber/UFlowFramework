using UnityEngine;

namespace PowerCellStudio
{
    public partial class AssetsBundleManager
    {
        // 移除保护，key为bundleName，value为Bundle和移除时间
        private RemovedAssetHolder _removedAssetHolder;
        
        /// <summary>
        /// will unload bundle immediately.
        /// Unless you know what you're doing, using `AssetBundleManager.instance.DelAssetRef(string assetPath)` instead if you want to release a bundle
        /// </summary>
        /// <param name="bundleRef"></param>
        /// <returns></returns>
        public void UnloadAssetsBundle(string bundleName)
        {
            if (string.IsNullOrEmpty(bundleName)) return;
            if (_loadedBundles.TryGetCache(bundleName, out var bundle) && bundle)
            {
                var refCount = _loadedBundles.GetRefCount(bundleName);
                _loadedBundles.RemoveCache(bundleName);
                bundle.Unload(false);
                if (refCount > 0)
                {
                    var dependencies = GetBundleDependencies(bundleName);
                    for (var i = 0; i < dependencies.Length; i++)
                    {
                        DelSingleBundleRef(dependencies[i], refCount);
                    }
                }
            }
            Resources.UnloadUnusedAssets();
        }

        public void UnloadAllAssetsBundle()
        {
            _removedAssetHolder?.Clear();
            AssetBundle.UnloadAllAssetBundles(false);
            var cached = _loadedBundles.GetAll();
            foreach (var (bundleName, bundleRef) in cached)
            {
                _bundleRefCountBuffer.Remove(bundleName);
                if (bundleRef.asset)
                {
                    bundleRef.asset.Unload(true);
                }
                bundleRef.Dispose();
            }
            _loadedBundles.Clear();
            _bundleRefCountBuffer.Clear();
            var cachedAssets = _loadedAssets.GetAll();
            foreach (var (_, assetRef) in cachedAssets)
            {
                assetRef.Dispose();
            }
            _loadedAssets.Clear();
            _bundleIndex?.ClearUnused();
            Resources.UnloadUnusedAssets();
        }

        public void ClearUnusedAsset()
        {
            var removedAssets = _loadedAssets.ClearUnusedAssets();
            foreach (var (assetPath, _) in removedAssets)
            {
                var owningBundleName = _bundleIndex?.GetBundleNameByAsset(assetPath);
                if (!string.IsNullOrEmpty(owningBundleName))
                    DelBundleRef(owningBundleName, 1);
            }
            
            _bundleIndex?.ClearUnused();
            var removeBundle = _loadedBundles.ClearUnusedAssets();
            foreach (var (bundleName, removedBundle) in removeBundle)
            {
                if (!removedBundle) continue;
                _removedAssetHolder?.Push(bundleName, removedBundle, delayUnloadDuration);
            }
        }

    }
}