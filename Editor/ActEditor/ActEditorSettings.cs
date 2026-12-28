using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 项目级 Act 编辑器配置：保存 Act 资产扫描根目录与项目共用的专用 ACT 场景路径（都相对工程根、位于 Assets/ 内）。
    /// Project-level Act editor settings storing the Act asset scan root and the dedicated ACT scene path. Both are
    /// normalized project-relative paths under Assets/; invalid input never replaces the effective value.
    /// </summary>
    public sealed class ActEditorSettings : ScriptableObject
    {
        public const string DefaultRootDirectory = "Assets/Res/Act";
        public const string DefaultActPreviewScenePath = ActPreviewScenePath.DefaultScenePath;
        public const string SettingsAssetPath = "Assets/UFlowFramework/Editor/ActEditor/ActEditorSettings.asset";

        [SerializeField] private string actRootDirectory = DefaultRootDirectory;
        // 旧设置资产没有该字段或值为空白时，属性按 DefaultActPreviewScenePath 解释，不主动回写；只有改路径时才持久化。
        [SerializeField] private string actPreviewScenePath = DefaultActPreviewScenePath;

        private static ActEditorSettings s_cached;

        /// <summary>当前生效的根目录（规范化后的项目相对路径）。Effective normalized scan root.</summary>
        public string ActRootDirectory => actRootDirectory;

        /// <summary>
        /// 当前生效的专用 ACT 场景路径（工程相对、Assets/ 下 .unity）。旧设置资产缺失该字段或值为空白时回退默认路径；
        /// 只有通过 <see cref="TrySetActPreviewScenePath"/> 改了有效路径才会写回设置资产。
        /// </summary>
        public string ActPreviewSceneAssetPath =>
            string.IsNullOrWhiteSpace(actPreviewScenePath) ? DefaultActPreviewScenePath : actPreviewScenePath.Trim();

        /// <summary>
        /// 取得工程配置资产；缺失时在固定路径创建默认配置并落盘。
        /// Loads the project settings asset, creating it with the default root when absent.
        /// </summary>
        public static ActEditorSettings Load(bool reload = false)
        {
            if (!reload && s_cached != null)
            {
                return s_cached;
            }

            var asset = AssetDatabase.LoadAssetAtPath<ActEditorSettings>(SettingsAssetPath);
            if (asset == null)
            {
                var folder = Path.GetDirectoryName(SettingsAssetPath).Replace('\\', '/');
                EnsureFolder(folder);
                asset = CreateInstance<ActEditorSettings>();
                asset.actRootDirectory = DefaultRootDirectory;
                asset.actPreviewScenePath = DefaultActPreviewScenePath;
                AssetDatabase.CreateAsset(asset, SettingsAssetPath);
                EditorUtility.SetDirty(asset);
                AssetDatabase.SaveAssets();
            }

            s_cached = asset;
            return asset;
        }

        /// <summary>丢弃内存缓存，使下次读取回到磁盘资产（域重载或外部修改后使用）。</summary>
        public static void ClearCache()
        {
            s_cached = null;
        }

        /// <summary>
        /// 校验并尝试修改根目录；非法输入返回 false 并给出中文原因，生效值与磁盘内容保持不变。
        /// Validates and applies a new scan root. Invalid input keeps both effective and persisted values.
        /// </summary>
        public bool TrySetRootDirectory(string input, out string error)
        {
            if (!TryValidateRootDirectory(input, out var normalized, out error))
            {
                return false;
            }

            if (string.Equals(actRootDirectory, normalized, StringComparison.Ordinal))
            {
                return true;
            }

            actRootDirectory = normalized;
            EditorUtility.SetDirty(this);
            AssetDatabase.SaveAssets();
            return true;
        }

        /// <summary>
        /// 校验专用 ACT 场景路径输入：先按 <see cref="ActPreviewScenePath"/> 做词法规范化，再由
        /// <see cref="ActPreviewSceneService.TryValidateScenePath"/> 做资产层检查（路径可尚不存在；已存在则必须是场景资产，
        /// 不得是文件夹或其它资产）。不修改设置、不创建目录或场景、不切换场景。成功时返回规范化路径。
        /// </summary>
        public static bool TryValidateActPreviewScenePath(string input, out string normalized, out string error)
        {
            return ActPreviewSceneService.TryValidateScenePath(input, out normalized, out error);
        }

        /// <summary>
        /// 校验并尝试修改专用 ACT 场景路径：有效输入规范化为工程相对 Assets/ 下 .unity 路径并立即持久化；
        /// 非法输入（含「已存在但不是场景资产」）返回 false 并给出可读原因，生效值与磁盘内容保持不变。
        /// 只切引用：不创建、移动、复制或删除任何场景；调用方在有效变更前负责停并还原正在运行的预览。
        /// </summary>
        public bool TrySetActPreviewScenePath(string input, out string error)
        {
            if (!TryValidateActPreviewScenePath(input, out var normalized, out error))
            {
                return false;
            }

            if (string.Equals(ActPreviewSceneAssetPath, normalized, StringComparison.Ordinal))
            {
                return true;
            }

            actPreviewScenePath = normalized;
            EditorUtility.SetDirty(this);
            AssetDatabase.SaveAssets();
            return true;
        }

        /// <summary>
        /// 校验根目录文本：非空、以 Assets/ 开头、逐段合法且规范化后仍位于工程内。
        /// </summary>
        public static bool TryValidateRootDirectory(string input, out string normalized, out string error)
        {
            normalized = null;
            error = null;

            if (string.IsNullOrWhiteSpace(input))
            {
                error = "Act 根目录不能为空，请填写 Assets/ 下的路径（例如 Assets/Res/Act）。";
                return false;
            }

            var candidate = input.Trim().Replace('\\', '/');
            while (candidate.Length > 1 && candidate.EndsWith("/", StringComparison.Ordinal))
            {
                candidate = candidate.Substring(0, candidate.Length - 1);
            }

            if (!candidate.StartsWith("Assets/", StringComparison.Ordinal) || candidate.Length <= "Assets/".Length)
            {
                error = "Act 根目录必须是以 Assets/ 开头的工程内路径（例如 Assets/Res/Act）。";
                return false;
            }

            if (candidate.IndexOf(':') >= 0 || candidate.IndexOf('\0') >= 0)
            {
                error = "Act 根目录不能包含驱动器或非法字符。";
                return false;
            }

            var invalidChars = Path.GetInvalidPathChars();
            for (var i = 0; i < candidate.Length; i++)
            {
                var c = candidate[i];
                if (c == '<' || c == '>' || c == '"' || c == '|' || c == '?' || c == '*' || Array.IndexOf(invalidChars, c) >= 0)
                {
                    error = "Act 根目录包含文件名非法字符：" + c;
                    return false;
                }
            }

            var segments = candidate.Split('/');
            if (segments.Length < 2 || !string.Equals(segments[0], "Assets", StringComparison.Ordinal))
            {
                error = "Act 根目录必须从 Assets/ 开始，且位于工程目录内。";
                return false;
            }

            for (var i = 1; i < segments.Length; i++)
            {
                var segment = segments[i];
                if (segment.Length == 0 || segment == "." || segment == ".." || segment.Trim().Length == 0 ||
                    segment.EndsWith(".", StringComparison.Ordinal) || segment.EndsWith(" ", StringComparison.Ordinal))
                {
                    error = "Act 根目录包含空段、相对跳转或首尾非法的目录名：" + candidate;
                    return false;
                }
            }

            var dataPath = Application.dataPath;
            if (string.IsNullOrEmpty(dataPath))
            {
                error = "无法确定 Unity 工程目录。";
                return false;
            }

            var projectRoot = Path.GetDirectoryName(dataPath);
            if (string.IsNullOrEmpty(projectRoot))
            {
                error = "无法确定 Unity 工程目录。";
                return false;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(Path.Combine(projectRoot, candidate));
            }
            catch (Exception ex)
            {
                error = "Act 根目录路径无效：" + ex.Message;
                return false;
            }

            var fullRoot = Path.GetFullPath(projectRoot).Replace('\\', '/').TrimEnd('/') + "/";
            var normalizedFull = fullPath.Replace('\\', '/');
            if (!normalizedFull.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) ||
                normalizedFull.Length <= fullRoot.Length)
            {
                error = "Act 根目录必须位于当前 Unity 工程目录内。";
                return false;
            }

            normalized = candidate;
            return true;
        }

        private static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            var parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent) && parent != "Assets")
            {
                EnsureFolder(parent);
            }

            if (!string.IsNullOrEmpty(parent))
            {
                AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
            }
        }
    }
}
