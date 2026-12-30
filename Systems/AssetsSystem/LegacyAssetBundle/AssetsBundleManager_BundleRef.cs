using System;
using System.Collections.Generic;

namespace PowerCellStudio
{
    public partial class AssetsBundleManager
    {
        private Dictionary<string, int> _bundleRefCountBuffer = new Dictionary<string, int>();
        
        public void AddBundleRef(string bundleName, int count = 1)
        {
            if (string.IsNullOrEmpty(bundleName) || count <= 0) return;
            AddSingleBundleRef(bundleName, count);
            var dependencies = GetBundleDependencies(bundleName);
            for (var i = 0; i < dependencies.Length; i++)
            {
                AddSingleBundleRef(dependencies[i], count);
            }
        }

        public void DelBundleRef(string bundleName, int count = 1)
        {
            if (string.IsNullOrEmpty(bundleName) || count <= 0) return;
            var actualCount = DelSingleBundleRef(bundleName, count);
            if (actualCount <= 0) return;
            var dependencies = GetBundleDependencies(bundleName);
            for (var i = 0; i < dependencies.Length; i++)
            {
                DelSingleBundleRef(dependencies[i], actualCount);
            }
        }

        private void AddSingleBundleRef(string bundleName, int count)
        {
            if (string.IsNullOrEmpty(bundleName) || count <= 0) return;
            if (_loadedBundles.TryGetCache(bundleName, out var bundle) && bundle)
            {
                _loadedBundles.AddRef(bundleName, count);
                return;
            }
            if (_removedAssetHolder != null && _removedAssetHolder.TryGetBundle(bundleName, out var removedBundle) && removedBundle)
            {
                _loadedBundles.AddCache(bundleName, removedBundle, disposeRefLine);
                RestoreBufferedBundleRef(bundleName);
                _loadedBundles.AddRef(bundleName, count);
                return;
            }
            _bundleRefCountBuffer.TryGetValue(bundleName, out var bufferedRef);
            _bundleRefCountBuffer[bundleName] = bufferedRef + count;
        }

        private int DelSingleBundleRef(string bundleName, int count)
        {
            if (string.IsNullOrEmpty(bundleName) || count <= 0) return 0;
            if (_loadedBundles.TryGetCache(bundleName, out var bundle) && bundle)
            {
                var before = _loadedBundles.GetRefCount(bundleName);
                if (before <= 0) return 0;
                var actualCount = Math.Min(count, before);
                _loadedBundles.TryDelRef(bundleName, actualCount, out _);
                if (before - actualCount <= 0)
                {
                    _loadedBundles.RemoveCache(bundleName);
                    if (_removedAssetHolder != null)
                        _removedAssetHolder.Push(bundleName, bundle, delayUnloadDuration);
                }
                return actualCount;
            }
            if (_bundleRefCountBuffer.TryGetValue(bundleName, out var bufferedRef))
            {
                if (bufferedRef <= 0)
                {
                    _bundleRefCountBuffer.Remove(bundleName);
                    return 0;
                }
                var actualCount = Math.Min(count, bufferedRef);
                var left = bufferedRef - actualCount;
                if (left <= 0)
                    _bundleRefCountBuffer.Remove(bundleName);
                else
                    _bundleRefCountBuffer[bundleName] = left;
                return actualCount;
            }
            return 0;
        }

        private void RestoreBufferedBundleRef(string bundleName)
        {
            if (!_bundleRefCountBuffer.TryGetValue(bundleName, out var bufferedRef))
                return;
            _bundleRefCountBuffer.Remove(bundleName);
            if (bufferedRef > 0)
                _loadedBundles.AddRef(bundleName, bufferedRef);
        }
    }
}