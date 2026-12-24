using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 项目级 Act 编辑器配置：保存 Act 资产扫描根目录（相对工程根，始终位于 Assets/ 内）。
    /// Project-level Act editor settings storing the Act asset scan root. The root is always a
    /// normalized project-relative path under Assets/; invalid input never replaces the effective value.
    /// </summary>
    public sealed class ActEditorSettings : ScriptableObject
    {
        public const string DefaultRootDirectory = "Assets/Res/Act";
        public const string SettingsAssetPath = "Assets/UFlowFramework/Editor/ActEditor/ActEditorSettings.asset";

        [SerializeField] private string actRootDirectory = DefaultRootDirectory;

        private static ActEditorSettings s_cached;

        /// <summary>当前生效的根目录（规范化后的项目相对路径）。Effective normalized scan root.</summary>
        public string ActRootDirectory => actRootDirectory;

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
