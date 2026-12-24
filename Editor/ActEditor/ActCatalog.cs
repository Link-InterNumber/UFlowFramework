using System;
using System.Collections.Generic;
using PowerCellStudio.Act;
using UnityEditor;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>Act 文件列表中的一项。One Act asset entry in the catalog.</summary>
    public readonly struct ActCatalogEntry
    {
        public ActCatalogEntry(ActAsset asset, string assetPath, string relativePath, string name)
        {
            Asset = asset;
            AssetPath = assetPath;
            RelativePath = relativePath;
            Name = name;
        }

        public ActAsset Asset { get; }
        public string AssetPath { get; }
        public string RelativePath { get; }
        public string Name { get; }
    }

    /// <summary>
    /// 配置根目录下全部 ActAsset 的缓存目录：按名称排序，搜索只在内存里过滤。
    /// Cached Act asset catalog. Scanning is recursive, name-sorted, and only re-runs when the
    /// asset revision changes; text search never touches disk.
    /// </summary>
    public sealed class ActCatalog
    {
        private readonly List<ActCatalogEntry> _cache = new List<ActCatalogEntry>();
        private string _rootDirectory;
        private int _cacheRevision = -1;
        private bool _cacheValid;
        private static int s_revision;
        private static event Action s_changed;

        /// <summary>项目资产发生导入/移动/删除/重命名时触发（可能来自非本类的修改）。</summary>
        public static event Action Changed
        {
            add => s_changed += value;
            remove => s_changed -= value;
        }

        public static int Revision => s_revision;

        public ActCatalog(string rootDirectory)
        {
            _rootDirectory = NormalizeDirectory(rootDirectory);
        }

        /// <summary>当前扫描根目录（规范化后，不含末尾斜杠）。</summary>
        public string RootDirectory => _rootDirectory;

        /// <summary>切换根目录只重新扫描，不移动或修改既有资产。</summary>
        public void SetRootDirectory(string rootDirectory)
        {
            var normalized = NormalizeDirectory(rootDirectory);
            if (string.Equals(_rootDirectory, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _rootDirectory = normalized;
            Invalidate();
        }

        /// <summary>标记本目录缓存失效并让所有监视目录的视图刷新。</summary>
        public void Invalidate()
        {
            _cacheValid = false;
        }

        /// <summary>任何资产数据库变更后调用：递增版本号并通知列表视图。</summary>
        public static void NotifyAssetDatabaseChanged()
        {
            s_revision++;
            s_changed?.Invoke();
        }

        private void EnsureCache()
        {
            if (_cacheValid && _cacheRevision == s_revision)
            {
                return;
            }

            _cache.Clear();
            _cacheRevision = s_revision;
            _cacheValid = true;

            if (string.IsNullOrEmpty(_rootDirectory) || !AssetDatabase.IsValidFolder(_rootDirectory))
            {
                return;
            }

            var prefix = _rootDirectory + "/";
            var guids = AssetDatabase.FindAssets("t:ActAsset", new[] { _rootDirectory });
            for (var i = 0; i < guids.Length; i++)
            {
                var assetPath = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith(prefix, StringComparison.Ordinal) ||
                    !assetPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var asset = AssetDatabase.LoadAssetAtPath<ActAsset>(assetPath);
                if (asset == null)
                {
                    continue;
                }

                var relative = assetPath.Substring(prefix.Length);
                var name = System.IO.Path.GetFileNameWithoutExtension(assetPath);
                _cache.Add(new ActCatalogEntry(asset, assetPath, relative, name));
            }

            _cache.Sort((left, right) =>
            {
                var byName = string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
                return byName != 0 ? byName : string.CompareOrdinal(left.AssetPath, right.AssetPath);
            });
        }

        /// <summary>取得当前缓存的只读快照（资产事件后自动重建）。</summary>
        public IReadOnlyList<ActCatalogEntry> GetAll()
        {
            EnsureCache();
            return _cache;
        }

        /// <summary>按名称做不区分大小写的实时子串过滤；空/空白搜索返回全部。</summary>
        public List<ActCatalogEntry> Search(string searchText)
        {
            EnsureCache();
            var results = new List<ActCatalogEntry>();
            var query = searchText == null ? string.Empty : searchText.Trim();
            if (query.Length == 0)
            {
                results.AddRange(_cache);
                return results;
            }

            for (var i = 0; i < _cache.Count; i++)
            {
                var entry = _cache[i];
                if (entry.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    results.Add(entry);
                }
            }

            return results;
        }

        internal static string NormalizeDirectory(string directory)
        {
            if (string.IsNullOrEmpty(directory))
            {
                return string.Empty;
            }

            var normalized = directory.Trim().Replace('\\', '/');
            while (normalized.Length > 1 && normalized.EndsWith("/", StringComparison.Ordinal))
            {
                normalized = normalized.Substring(0, normalized.Length - 1);
            }

            return normalized;
        }
    }

    /// <summary>把 Unity 资产数据库的导入回调桥接到目录缓存失效。</summary>
    internal sealed class ActCatalogAssetPostprocessor : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets,
            string[] movedAssets, string[] movedFromAssetPaths, bool didDomainReload)
        {
            ActCatalog.NotifyAssetDatabaseChanged();
        }
    }
}
