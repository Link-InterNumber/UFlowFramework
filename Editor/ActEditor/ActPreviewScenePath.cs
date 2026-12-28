using System;
using System.IO;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 专用 ACT 场景路径的纯校验与规范化规则：由调用方显式传入工程根与用户输入，不读取或写入资产、不访问磁盘。
    /// Pure validation and normalization for the dedicated ACT preview scene path. The caller passes the
    /// project root together with the raw user input; nothing here touches the disk, the asset database,
    /// editor preferences, or editor sessions.
    /// </summary>
    public static class ActPreviewScenePath
    {
        /// <summary>默认专用 ACT 场景路径（工程相对、位于 Assets/ 下、以 .unity 结尾）。</summary>
        public const string DefaultScenePath = "Assets/Res/Act/ActPreview.unity";

        /// <summary>工程资源根目录名（大小写敏感，必须是 <c>Assets</c>）。</summary>
        public const string AssetsFolderName = "Assets";

        /// <summary>允许的场景资产扩展名（大小写敏感，必须是 <c>.unity</c>）。</summary>
        public const string SceneExtension = ".unity";

        /// <summary>
        /// 校验并规范化用户输入的专用场景路径。
        /// Validates and normalizes a user-entered dedicated scene path.
        /// <para>
        /// 有效输入返回 true：<paramref name="normalizedPath"/> 为以 <c>Assets/</c> 开头、以 <c>.unity</c> 结尾的
        /// 工程相对路径，分隔符统一为 <c>/</c> 且无冗余分隔符；<paramref name="error"/> 为 null。
        /// </para>
        /// <para>
        /// 非法输入返回 false：<paramref name="normalizedPath"/> 为 null，<paramref name="error"/> 为可直接显示的简短中文原因。
        /// </para>
        /// <para>
        /// 本方法只做字符串与词法路径校验：不检查目录或文件是否存在、不检查资产类型、不创建任何目录或场景；
        /// 目录缺失或场景文件尚不存在不会导致合法字面路径被拒绝。「已存在但不是场景资产」由资产层（06）另行验证。
        /// </para>
        /// </summary>
        /// <param name="projectRoot">Unity 工程根目录，由调用方显式传入（通常是工程目录路径）。不得为 null 或空白。</param>
        /// <param name="input">用户在设置入口输入的原始路径文本，可为 null。</param>
        /// <param name="normalizedPath">成功时为规范化后的工程相对 Assets/ 场景路径；失败时为 null。</param>
        /// <param name="error">失败时为简短中文原因；成功时为 null。</param>
        /// <returns>输入是否为合法的专用场景路径。</returns>
        public static bool TryNormalize(string projectRoot, string input, out string normalizedPath, out string error)
        {
            normalizedPath = null;
            error = null;

            if (string.IsNullOrWhiteSpace(projectRoot))
            {
                error = "无法确定 Unity 工程根目录，无法校验场景路径。";
                return false;
            }

            if (string.IsNullOrWhiteSpace(input))
            {
                error = "场景路径不能为空，请填写 Assets/ 下的 .unity 场景路径（例如 Assets/Res/Act/ActPreview.unity）。";
                return false;
            }

            string projectRootFull;
            try
            {
                projectRootFull = TrimTrailingSeparators(Path.GetFullPath(projectRoot.Trim()).Replace('\\', '/'));
            }
            catch (Exception)
            {
                error = "Unity 工程根目录路径无效，无法校验场景路径。";
                return false;
            }

            var candidate = input.Trim();

            // 以 / 或 \ 开头：绝对路径、网络路径（UNC）或根相对路径，一律视为工程外路径。
            if (candidate[0] == '/' || candidate[0] == '\\')
            {
                error = "场景路径必须是工程内相对路径，不能是绝对路径或网络路径。";
                return false;
            }

            // 冒号同时覆盖驱动器盘符（C:/...、C:...）与备用数据流（xxx.unity:stream）。
            if (candidate.IndexOf(':') >= 0)
            {
                error = "场景路径不能使用绝对路径或驱动器盘符，也不能包含非法字符“:”。";
                return false;
            }

            if (TryFindInvalidCharacter(candidate, out var invalidCharacter))
            {
                error = char.IsControl(invalidCharacter)
                    ? "场景路径包含控制字符等非法字符，请检查输入。"
                    : "场景路径包含非法字符“" + invalidCharacter + "”。";
                return false;
            }

            // 以 ./、../（含反斜杠写法）开头的相对跳转，直接给出相对跳转原因。
            if (StartsWithRelativeJump(candidate))
            {
                error = "场景路径必须是 Assets/ 开头的工程相对路径，不能包含“.”或“..”相对跳转。";
                return false;
            }

            // 反斜杠统一为 /；连续分隔符与末尾冗余分隔符折叠掉（如 Assets\\Res//Act/ -> Assets/Res/Act）。
            candidate = CollapseSeparators(candidate.Replace('\\', '/'));

            if (!candidate.StartsWith("Assets/", StringComparison.Ordinal))
            {
                if (string.Equals(candidate, "Assets", StringComparison.Ordinal))
                {
                    error = "场景路径不能只有 Assets/ 目录，必须包含 .unity 场景文件名。";
                    return false;
                }

                if (candidate.StartsWith("assets/", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(candidate, "assets", StringComparison.OrdinalIgnoreCase))
                {
                    error = "场景路径必须以大写开头的 Assets/ 起始（例如 Assets/Res/Act/ActPreview.unity）。";
                    return false;
                }

                error = "场景路径必须是以 Assets/ 开头的工程内相对路径（例如 Assets/Res/Act/ActPreview.unity）。";
                return false;
            }

            // candidate 以 "Assets/" 开头且已折叠冗余分隔符，故 segments[0] 必为 "Assets"、长度至少为 2、且不含空段。
            var segments = candidate.Split('/');

            for (var i = 1; i < segments.Length - 1; i++)
            {
                var segmentError = ValidateDirectorySegment(segments[i]);
                if (segmentError != null)
                {
                    error = segmentError;
                    return false;
                }
            }

            var fileNameError = ValidateFileName(segments[segments.Length - 1]);
            if (fileNameError != null)
            {
                error = fileNameError;
                return false;
            }

            // 词法层面的工程内归属校验：规范化结果必须落在传入工程根的 Assets/ 下（不访问磁盘）。
            string resolvedScenePath;
            try
            {
                var combined = Path.Combine(projectRoot.Trim(), candidate.Replace('/', Path.DirectorySeparatorChar));
                resolvedScenePath = Path.GetFullPath(combined).Replace('\\', '/');
            }
            catch (Exception)
            {
                error = "场景路径无法规范化为工程内路径，请检查路径格式。";
                return false;
            }

            var assetsRootFull = projectRootFull == "/"
                ? "/" + AssetsFolderName + "/"
                : projectRootFull + "/" + AssetsFolderName + "/";

            if (!resolvedScenePath.StartsWith(assetsRootFull, StringComparison.OrdinalIgnoreCase))
            {
                error = "场景路径必须位于当前 Unity 工程的 Assets/ 目录内。";
                return false;
            }

            normalizedPath = candidate;
            return true;
        }

        private static string CollapseSeparators(string path)
        {
            var parts = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            return string.Join("/", parts);
        }

        private static string TrimTrailingSeparators(string path)
        {
            var end = path.Length;
            while (end > 1 && path[end - 1] == '/')
            {
                end--;
            }

            return end == path.Length ? path : path.Substring(0, end);
        }

        private static bool StartsWithRelativeJump(string candidate)
        {
            return candidate.StartsWith("./", StringComparison.Ordinal) ||
                   candidate.StartsWith(".\\", StringComparison.Ordinal) ||
                   candidate.StartsWith("../", StringComparison.Ordinal) ||
                   candidate.StartsWith("..\\", StringComparison.Ordinal);
        }

        private static bool TryFindInvalidCharacter(string candidate, out char invalidCharacter)
        {
            for (var i = 0; i < candidate.Length; i++)
            {
                var c = candidate[i];
                if (char.IsControl(c) || c == '<' || c == '>' || c == '"' || c == '|' || c == '?' || c == '*' || c == ':')
                {
                    invalidCharacter = c;
                    return true;
                }
            }

            invalidCharacter = '\0';
            return false;
        }

        private static string ValidateDirectorySegment(string segment)
        {
            if (segment.Length == 0 || segment.Trim().Length == 0)
            {
                return "场景路径的目录名不能为空或仅空白。";
            }

            if (segment == "." || segment == "..")
            {
                return "场景路径不能包含“.”或“..”相对跳转段。";
            }

            if (char.IsWhiteSpace(segment[0]) || char.IsWhiteSpace(segment[segment.Length - 1]))
            {
                return "场景路径的目录名不能以空白开头或结尾。";
            }

            if (segment[0] == '.' || segment[segment.Length - 1] == '.')
            {
                return "场景路径的目录名不能以“.”开头或结尾。";
            }

            return null;
        }

        private static string ValidateFileName(string fileName)
        {
            if (fileName.Length == 0 || fileName.Trim().Length == 0)
            {
                return "场景路径缺少场景文件名，必须形如 Assets/Res/Act/xxx.unity。";
            }

            if (fileName == "." || fileName == "..")
            {
                return "场景路径不能包含“.”或“..”相对跳转段。";
            }

            if (!fileName.EndsWith(SceneExtension, StringComparison.Ordinal))
            {
                return "场景路径必须以 .unity 文件名结尾，不能只填目录（例如 Assets/Res/Act/ActPreview.unity）。";
            }

            var stem = fileName.Substring(0, fileName.Length - SceneExtension.Length);
            if (stem.Length == 0 || stem.Trim().Length == 0)
            {
                return "场景路径缺少场景文件名，必须形如 Assets/Res/Act/xxx.unity。";
            }

            if (char.IsWhiteSpace(stem[0]) || char.IsWhiteSpace(stem[stem.Length - 1]))
            {
                return "场景文件名不能以空白开头或结尾。";
            }

            if (stem[0] == '.' || stem[stem.Length - 1] == '.')
            {
                return "场景文件名不能以“.”开头，也不能在扩展名前以“.”结尾。";
            }

            return null;
        }
    }
}
