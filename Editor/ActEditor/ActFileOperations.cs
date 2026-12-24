using System;
using System.IO;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// Act 资产文件操作：新建、复制、重命名、删除、定位全部走 AssetDatabase。
    /// File operations on Act assets. All persistence goes through AssetDatabase so the
    /// project importer, asset events and undo-safe asset identity stay consistent.
    /// </summary>
    public static class ActFileOperations
    {
        public const string DefaultNewActName = "NewAct";

        /// <summary>
        /// 在配置根目录内新建一个带默认空轨道的 Act；根目录不存在时自动创建，名称冲突时自动找唯一路径。
        /// Creates a new Act with one empty default track inside the configured root.
        /// Missing root folders are created; duplicate file names get a unique suffix.
        /// </summary>
        public static bool TryCreateNew(string rootDirectory, string preferredName, out string assetPath, out string error)
        {
            assetPath = null;
            error = null;

            if (!ActEditorSettings.TryValidateRootDirectory(rootDirectory, out var normalizedRoot, out error))
            {
                return false;
            }

            if (!TryNormalizeFileName(preferredName, DefaultNewActName, out var baseName, out error))
            {
                return false;
            }

            try
            {
                if (!EnsureFolder(normalizedRoot))
                {
                    error = "无法创建 Act 根目录：" + normalizedRoot;
                    return false;
                }

                var uniqueName = FindUniqueAssetName(normalizedRoot, baseName);
                var path = normalizedRoot + "/" + uniqueName + ".asset";
                var asset = ActAsset.CreateNew();
                asset.name = uniqueName;
                AssetDatabase.CreateAsset(asset, path);
                EditorUtility.SetDirty(asset);
                AssetDatabase.SaveAssets();
                assetPath = path;
                return true;
            }
            catch (Exception ex)
            {
                error = "新建 Act 失败：" + ex.Message;
                assetPath = null;
                return false;
            }
        }

        /// <summary>
        /// 在同一文件夹内复制一份独立 Act；为每个节点换发新的 GUID，避免与原 Act 共享节点身份。
        /// Duplicates an Act next to its source and re-issues every node id so the copy is independent.
        /// </summary>
        public static bool TryDuplicate(string sourceAssetPath, out string duplicatedAssetPath, out string error)
        {
            duplicatedAssetPath = null;
            error = null;

            var source = string.IsNullOrEmpty(sourceAssetPath) ? null : AssetDatabase.LoadAssetAtPath<ActAsset>(sourceAssetPath);
            if (source == null)
            {
                error = "找不到要复制的 Act 资产：" + sourceAssetPath;
                return false;
            }

            var folder = Path.GetDirectoryName(sourceAssetPath).Replace('\\', '/');
            var baseName = Path.GetFileNameWithoutExtension(sourceAssetPath);
            try
            {
                var copyName = FindUniqueAssetName(folder, baseName + " Copy");
                var destinationPath = folder + "/" + copyName + ".asset";
                if (!AssetDatabase.CopyAsset(sourceAssetPath, destinationPath))
                {
                    error = "复制 Act 资产失败：" + sourceAssetPath;
                    return false;
                }

                var copy = AssetDatabase.LoadAssetAtPath<ActAsset>(destinationPath);
                if (copy == null)
                {
                    error = "复制后的 Act 资产无法加载：" + destinationPath;
                    return false;
                }

                copy.name = copyName;
                if (copy.tracks != null)
                {
                    for (var i = 0; i < copy.tracks.Count; i++)
                    {
                        var track = copy.tracks[i];
                        if (track == null || track.nodes == null)
                        {
                            continue;
                        }

                        for (var j = 0; j < track.nodes.Count; j++)
                        {
                            var node = track.nodes[j];
                            if (node != null)
                            {
                                node.AssignNewId();
                            }
                        }
                    }
                }

                EditorUtility.SetDirty(copy);
                AssetDatabase.SaveAssets();
                duplicatedAssetPath = destinationPath;
                return true;
            }
            catch (Exception ex)
            {
                error = "复制 Act 失败：" + ex.Message;
                duplicatedAssetPath = null;
                return false;
            }
        }

        /// <summary>
        /// 只重命名资产文件名，不改变轨道或节点 id。失败时返回 AssetDatabase 的原始错误。
        /// Renames the asset file through AssetDatabase without touching node or track data.
        /// </summary>
        public static bool TryRename(string sourceAssetPath, string newFileName, out string renamedAssetPath, out string error)
        {
            renamedAssetPath = null;
            error = null;

            if (AssetDatabase.LoadAssetAtPath<ActAsset>(sourceAssetPath) == null)
            {
                error = "找不到要重命名的 Act 资产：" + sourceAssetPath;
                return false;
            }

            if (!TryNormalizeFileName(newFileName, null, out var baseName, out error))
            {
                return false;
            }

            var folder = Path.GetDirectoryName(sourceAssetPath).Replace('\\', '/');
            var destinationPath = folder + "/" + baseName + ".asset";
            if (string.Equals(destinationPath, sourceAssetPath, StringComparison.Ordinal))
            {
                renamedAssetPath = sourceAssetPath;
                return true;
            }

            if (AssetDatabase.LoadMainAssetAtPath(destinationPath) != null)
            {
                error = "同名 Act 已存在：" + destinationPath;
                return false;
            }

            var moveError = AssetDatabase.MoveAsset(sourceAssetPath, destinationPath);
            if (!string.IsNullOrEmpty(moveError))
            {
                error = "重命名失败：" + moveError;
                return false;
            }

            if (AssetDatabase.LoadAssetAtPath<ActAsset>(destinationPath) == null)
            {
                error = "重命名后无法加载资产：" + destinationPath;
                return false;
            }

            renamedAssetPath = destinationPath;
            return true;
        }

        /// <summary>删除 Act 资产。Deletes the asset through AssetDatabase.</summary>
        public static bool TryDelete(string assetPath, out string error)
        {
            error = null;
            if (AssetDatabase.LoadAssetAtPath<ActAsset>(assetPath) == null)
            {
                error = "找不到要删除的 Act 资产：" + assetPath;
                return false;
            }

            if (!AssetDatabase.DeleteAsset(assetPath))
            {
                error = "删除 Act 资产失败：" + assetPath;
                return false;
            }

            return true;
        }

        /// <summary>在 Project 窗口中定位资产；成功返回 true。Pings the asset in the Project window.</summary>
        public static bool Ping(string assetPath)
        {
            if (AssetDatabase.LoadAssetAtPath<ActAsset>(assetPath) == null)
            {
                return false;
            }

            // PingObject alone highlights the asset in the Project window without stealing focus.
            EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(assetPath));
            return true;
        }

        /// <summary>为目录内资产名找唯一路径：如果已存在同名资产则追加递增数字。</summary>
        public static string FindUniqueAssetName(string folder, string baseName)
        {
            var candidate = baseName;
            var suffix = 1;
            while (AssetDatabase.LoadMainAssetAtPath(folder + "/" + candidate + ".asset") != null ||
                   File.Exists(folder + "/" + candidate + ".asset"))
            {
                candidate = baseName + " " + suffix;
                suffix++;
            }

            return candidate;
        }

        /// <summary>递归创建工程内目录；失败返回 false。Creates a project folder recursively.</summary>
        public static bool EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder))
            {
                return false;
            }

            folder = folder.Replace('\\', '/').TrimEnd('/');
            if (AssetDatabase.IsValidFolder(folder))
            {
                return true;
            }

            if (folder == "Assets")
            {
                return true;
            }

            var parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            var leaf = Path.GetFileName(folder);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(leaf))
            {
                return false;
            }

            if (!EnsureFolder(parent))
            {
                return false;
            }

            var guid = AssetDatabase.CreateFolder(parent, leaf);
            return !string.IsNullOrEmpty(guid);
        }

        /// <summary>校验用户输入的文件名（不含路径与扩展名）；非法时给出中文错误。</summary>
        public static bool TryNormalizeFileName(string input, string fallbackWhenEmpty, out string baseName, out string error)
        {
            baseName = null;
            error = null;

            var candidate = input == null ? string.Empty : input.Trim();
            if (candidate.Length == 0)
            {
                if (fallbackWhenEmpty == null)
                {
                    error = "Act 文件名不能为空。";
                    return false;
                }

                candidate = fallbackWhenEmpty;
            }

            if (candidate.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
            {
                candidate = candidate.Substring(0, candidate.Length - ".asset".Length);
            }

            if (candidate.Length == 0)
            {
                error = "Act 文件名不能为空。";
                return false;
            }

            if (candidate == "." || candidate == ".." || candidate != candidate.Trim() ||
                candidate.EndsWith(".", StringComparison.Ordinal) || candidate.EndsWith(" ", StringComparison.Ordinal))
            {
                error = "Act 文件名不能以点或空格结尾，也不能只包含相对路径。";
                return false;
            }

            var invalidChars = Path.GetInvalidFileNameChars();
            for (var i = 0; i < candidate.Length; i++)
            {
                var c = candidate[i];
                if (c == '/' || c == '\\' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' ||
                    c == '|' || Array.IndexOf(invalidChars, c) >= 0)
                {
                    error = "Act 文件名不能包含路径分隔符或非法字符：" + c;
                    return false;
                }
            }

            baseName = candidate;
            return true;
        }
    }
}
