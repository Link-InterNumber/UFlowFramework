using System;
using System.Collections.Generic;
using PowerCellStudio.Act;
using UnityEditor;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 文件列表的编辑期会话：持有扫描目录、搜索词与当前打开的 Act，并把文件操作后的
    /// 选中态变化统一收口。窗口只订阅它的事件重绘；不依赖 VisualElement，可在 EditMode 测试。
    /// Editing session shared by the file browser UI: owns the catalog, search text, current Act,
    /// and coordinates selection after asset mutations. Contains no view dependency.
    /// </summary>
    public sealed class ActEditorSession : IDisposable
    {
        private readonly ActCatalog _catalog;
        private ActEditorSettings _settings;
        private string _currentAssetPath;
        private ActAsset _currentAsset;

        public ActEditorSession(ActEditorSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _catalog = new ActCatalog(settings.ActRootDirectory);
            ActCatalog.Changed += OnAssetDatabaseChanged;
        }

        /// <summary>当前生效设置。Current project settings used for the scan root.</summary>
        public ActEditorSettings Settings
        {
            get => _settings;
            private set => _settings = value;
        }

        /// <summary>配置的扫描根目录。Configured scan root.</summary>
        public string RootDirectory => _catalog.RootDirectory;

        /// <summary>当前搜索文本（不区分大小写的名称子串）。Current name filter text.</summary>
        public string SearchText { get; set; } = string.Empty;

        /// <summary>当前打开的 Act；搜索过滤不会改变它。The opened Act; search never clears it.</summary>
        public ActAsset CurrentAsset => _currentAsset;

        public string CurrentAssetPath => _currentAssetPath;

        public bool HasCurrentAsset => _currentAsset != null;

        /// <summary>当前搜索过滤后的可见列表；纯内存过滤。Filtered catalog view for the file list.</summary>
        public IReadOnlyList<ActCatalogEntry> VisibleEntries => _catalog.Search(SearchText);

        /// <summary>未经搜索过滤的全部条目。The unfiltered entry list.</summary>
        public IReadOnlyList<ActCatalogEntry> AllEntries => _catalog.GetAll();

        /// <summary>当前打开 Act 变化（选择、创建、复制、重命名、删除、外部消失）。</summary>
        public event Action CurrentAssetChanged;

        /// <summary>目录、搜索或资产数据库变化导致列表需要重绘。</summary>
        public event Action CatalogChanged;

        /// <summary>会话发现当前资产被外部删除等需要提示用户的问题。</summary>
        public event Action<string> ErrorReported;

        public void ReloadSettings()
        {
            var beforeRoot = _catalog.RootDirectory;
            Settings = ActEditorSettings.Load(true);
            _catalog.SetRootDirectory(Settings.ActRootDirectory);
            if (!string.Equals(beforeRoot, _catalog.RootDirectory, StringComparison.Ordinal))
            {
                CatalogChanged?.Invoke();
            }
        }

        /// <summary>修改根目录只切换扫描位置，不移动或修改既有资产，也不关闭其它位置的当前 Act。</summary>
        public bool TrySetRootDirectory(string input, out string error)
        {
            if (!Settings.TrySetRootDirectory(input, out error))
            {
                return false;
            }

            _catalog.SetRootDirectory(Settings.ActRootDirectory);
            CatalogChanged?.Invoke();
            return true;
        }

        /// <summary>按路径打开 Act；不存在返回 false 且不改变当前选择。搜索词保持不变。</summary>
        public bool Open(string assetPath)
        {
            var asset = string.IsNullOrEmpty(assetPath) ? null : AssetDatabase.LoadAssetAtPath<ActAsset>(assetPath);
            if (asset == null)
            {
                return false;
            }

            SetCurrent(asset, assetPath);
            return true;
        }

        /// <summary>按目录条目打开 Act。Opens a catalog entry.</summary>
        public bool Open(ActCatalogEntry entry)
        {
            return entry.Asset != null && Open(entry.AssetPath);
        }

        /// <summary>在配置根目录内新建 Act 并选中它。Creates a new Act in the configured root and selects it.</summary>
        public bool TryCreateNew(out string error, string preferredName = ActFileOperations.DefaultNewActName)
        {
            error = null;
            if (!ActFileOperations.TryCreateNew(_settings.ActRootDirectory, preferredName, out var path, out error))
            {
                return false;
            }

            var asset = AssetDatabase.LoadAssetAtPath<ActAsset>(path);
            if (asset == null)
            {
                error = "新建后无法加载 Act 资产：" + path;
                return false;
            }

            SetCurrent(asset, path);
            CatalogChanged?.Invoke();
            return true;
        }

        /// <summary>复制当前 Act，选中新副本；无当前 Act 时返回 false。</summary>
        public bool TryDuplicateCurrent(out string error)
        {
            error = null;
            if (_currentAsset == null)
            {
                error = "没有打开的 Act 可复制。";
                return false;
            }

            if (!ActFileOperations.TryDuplicate(_currentAssetPath, out var copyPath, out error))
            {
                return false;
            }

            var copy = AssetDatabase.LoadAssetAtPath<ActAsset>(copyPath);
            if (copy == null)
            {
                error = "复制后无法加载 Act 资产：" + copyPath;
                return false;
            }

            SetCurrent(copy, copyPath);
            CatalogChanged?.Invoke();
            return true;
        }

        /// <summary>重命名当前 Act 文件；成功后当前 Act 与节点 id 保持。失败保留原路径。</summary>
        public bool TryRenameCurrent(string newFileName, out string error)
        {
            error = null;
            if (_currentAsset == null)
            {
                error = "没有打开的 Act 可重命名。";
                return false;
            }

            if (!ActFileOperations.TryRename(_currentAssetPath, newFileName, out var newPath, out error))
            {
                return false;
            }

            if (string.Equals(newPath, _currentAssetPath, StringComparison.Ordinal))
            {
                return true;
            }

            _currentAssetPath = newPath;
            CurrentAssetChanged?.Invoke();
            CatalogChanged?.Invoke();
            return true;
        }

        /// <summary>删除当前 Act 并清空当前选择。Deletes the current Act and clears the selection.</summary>
        public bool TryDeleteCurrent(out string error)
        {
            error = null;
            if (_currentAsset == null)
            {
                error = "没有打开的 Act 可删除。";
                return false;
            }

            if (!ActFileOperations.TryDelete(_currentAssetPath, out error))
            {
                return false;
            }

            _currentAsset = null;
            _currentAssetPath = null;
            CurrentAssetChanged?.Invoke();
            CatalogChanged?.Invoke();
            return true;
        }

        /// <summary>在 Project 窗口定位当前 Act。Pings the current Act.</summary>
        public bool PingCurrent()
        {
            return _currentAsset != null && ActFileOperations.Ping(_currentAssetPath);
        }

        /// <summary>清除当前打开 Act（不删除文件）。Clears the current selection without deleting.</summary>
        public void ClearCurrent()
        {
            if (_currentAsset == null && _currentAssetPath == null)
            {
                return;
            }

            _currentAsset = null;
            _currentAssetPath = null;
            CurrentAssetChanged?.Invoke();
        }

        /// <summary>
        /// 资产数据库或搜索文本变化后的统一入口：重扫（按版本号缓存失效）、
        /// 外部删除当前资产时清空选择，并通知视图重绘。
        /// </summary>
        public void NotifyCatalogInputChanged()
        {
            SynchronizeCurrentAsset();
            CatalogChanged?.Invoke();
        }

        private void SynchronizeCurrentAsset()
        {
            if (ReferenceEquals(_currentAsset, null))
            {
                return;
            }

            // A deleted asset leaves a managed wrapper whose native object is gone; AssetDatabase
            // then reports no path. Clear the managed reference and notify the view.
            var livePath = _currentAsset == null ? string.Empty : AssetDatabase.GetAssetPath(_currentAsset);
            if (string.IsNullOrEmpty(livePath))
            {
                _currentAsset = null;
                _currentAssetPath = null;
                CurrentAssetChanged?.Invoke();
                return;
            }

            // A renamed/moved asset keeps its instance identity; follow the new path instead of
            // dropping the open Act just because the old path disappeared.
            if (!string.Equals(livePath, _currentAssetPath, StringComparison.Ordinal))
            {
                _currentAssetPath = livePath;
                CurrentAssetChanged?.Invoke();
            }
        }

        private void SetCurrent(ActAsset asset, string assetPath)
        {
            _currentAsset = asset;
            _currentAssetPath = assetPath;
            CurrentAssetChanged?.Invoke();
        }

        private void OnAssetDatabaseChanged()
        {
            SynchronizeCurrentAsset();
            CatalogChanged?.Invoke();
        }

        public void Dispose()
        {
            ActCatalog.Changed -= OnAssetDatabaseChanged;
        }
    }
}
