using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>进入专用 ACT 场景时发生的结果类别（用于窗口反馈与测试断言）。</summary>
    public enum ActPreviewSceneEntryKind
    {
        /// <summary>未进入（校验失败、取消保存或打开/创建失败）。</summary>
        None = 0,

        /// <summary>专用场景此前已加载：只设为活动场景，未重开、未丢对象。</summary>
        Activated = 1,

        /// <summary>专用场景此前未加载：用 Unity Single 打开并激活。</summary>
        Opened = 2,

        /// <summary>配置路径尚无资产：按需创建空舞台、保存、导入并激活。</summary>
        Created = 3
    }

    /// <summary>进入专用 ACT 场景的结果：类别、规范化场景路径与实际场景。</summary>
    public struct ActPreviewSceneEntryResult
    {
        public ActPreviewSceneEntryKind Kind;
        public string ScenePath;
        public Scene Scene;

        public bool Succeeded => Kind != ActPreviewSceneEntryKind.None;
        public bool Created => Kind == ActPreviewSceneEntryKind.Created;
    }

    /// <summary>
    /// 编辑器侧专用 ACT 场景服务：把项目级配置路径映射到场景资产，负责路径的资产层校验、按需创建空舞台、
    /// 已有场景激活 / 未加载场景 Single 打开，以及启用 Build 场景列表检查与可见提示文案。
    /// 07+ 的直接预览通过这里判断「专用场景已加载且为活动场景」并取得专用 <see cref="Scene"/>。
    /// Editor-side dedicated ACT scene service: asset-layer path validation, on-demand empty-stage creation
    /// (one enabled perspective MainCamera with current-pipeline camera data + one enabled directional light),
    /// Single open / loaded-scene activation, and enabled build-list inspection. It never edits build settings.
    /// </summary>
    public static class ActPreviewSceneService
    {
        public const string CameraObjectName = "Main Camera";
        public const string DirectionalLightObjectName = "Directional Light";
        public const string UrpCameraDataTypeName = "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData";
        public const string UrpRuntimeAssemblyName = "Unity.RenderPipelines.Universal.Runtime";

        /// <summary>
        /// 测试/宿主接缝：进入专用场景需要切换当前场景时的保存确认。为 null 时调用 Unity 标准
        /// <see cref="EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo"/>（Save / Don't Save / Cancel）；
        /// 产品不使用自定义替换确认框。测试用它驱动取消/继续分支，真实模态另用 Unity 会话走查。
        /// </summary>
        public static Func<bool> SaveModifiedScenesConfirmation { get; set; }

        // ------------------------------------------------------------------ 路径与资产层校验

        /// <summary>Unity 工程根目录（绝对路径，正斜杠）；无法确定时为 null。</summary>
        public static string GetProjectRoot()
        {
            var dataPath = Application.dataPath;
            if (string.IsNullOrEmpty(dataPath))
            {
                return null;
            }

            var root = Path.GetDirectoryName(dataPath);
            return string.IsNullOrEmpty(root) ? null : root.Replace('\\', '/').TrimEnd('/');
        }

        /// <summary>
        /// 校验用户输入作为专用 ACT 场景路径是否可用：词法规则见 <see cref="ActPreviewScenePath"/>，随后做资产层检查。
        /// 路径尚不存在（目录也可缺失）视为可用；已存在则必须已是可导入的 .unity <see cref="SceneAsset"/>，
        /// 文件夹或其它资产占据该路径时拒绝，绝不覆盖。本方法不写设置、不创建目录/场景、不切换场景。
        /// </summary>
        public static bool TryValidateScenePath(string input, out string normalizedPath, out string error)
        {
            normalizedPath = null;
            error = null;

            var projectRoot = GetProjectRoot();
            if (string.IsNullOrEmpty(projectRoot))
            {
                error = "无法确定 Unity 工程根目录，无法校验专用 ACT 场景路径。";
                return false;
            }

            if (!ActPreviewScenePath.TryNormalize(projectRoot, input, out var normalized, out error))
            {
                return false;
            }

            if (!TryCheckSceneAssetSlot(projectRoot, normalized, out error))
            {
                return false;
            }

            normalizedPath = normalized;
            return true;
        }

        /// <summary>规范化后路径处是否已是可用的 .unity 场景资产。</summary>
        public static bool IsSceneAssetAtPath(string scenePath)
        {
            if (string.IsNullOrEmpty(scenePath))
            {
                return false;
            }

            var projectRoot = GetProjectRoot();
            if (string.IsNullOrEmpty(projectRoot))
            {
                return false;
            }

            return IsSceneAssetAtPath(scenePath, ToFullPath(projectRoot, scenePath));
        }

        private static bool TryCheckSceneAssetSlot(string projectRoot, string normalizedPath, out string error)
        {
            error = null;
            var fullPath = ToFullPath(projectRoot, normalizedPath);

            if (AssetDatabase.IsValidFolder(normalizedPath) || Directory.Exists(fullPath))
            {
                error = "该路径已存在同名文件夹，不是可用的 .unity 场景资产：" + normalizedPath;
                return false;
            }

            var existsInAssetDatabase = AssetDatabase.GetMainAssetTypeAtPath(normalizedPath) != null ||
                                        AssetDatabase.LoadAssetAtPath<SceneAsset>(normalizedPath) != null;
            if (File.Exists(fullPath) || existsInAssetDatabase)
            {
                if (IsSceneAssetAtPath(normalizedPath, fullPath))
                {
                    return true;
                }

                error = "该路径已存在但不是 Unity 场景资产，不能使用或覆盖：" + normalizedPath;
                return false;
            }

            if (HasNonFolderAncestor(projectRoot, normalizedPath))
            {
                error = "场景路径的上级路径已存在同名文件，不能在该位置创建场景：" + normalizedPath;
                return false;
            }

            return true;
        }

        private static bool IsSceneAssetAtPath(string assetPath, string fullPath)
        {
            if (!File.Exists(fullPath))
            {
                return false;
            }

            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(assetPath) != null)
            {
                return true;
            }

            return AssetDatabase.GetMainAssetTypeAtPath(assetPath) == typeof(SceneAsset);
        }

        private static bool HasNonFolderAncestor(string projectRoot, string normalizedPath)
        {
            var separator = normalizedPath.LastIndexOf('/');
            if (separator <= 0)
            {
                return false;
            }

            var current = normalizedPath.Substring(0, separator);
            while (!string.IsNullOrEmpty(current) && current.Length > "Assets".Length)
            {
                var full = ToFullPath(projectRoot, current);
                if (File.Exists(full) && !Directory.Exists(full))
                {
                    return true;
                }

                if (!AssetDatabase.IsValidFolder(current) && AssetDatabase.GetMainAssetTypeAtPath(current) != null)
                {
                    return true;
                }

                separator = current.LastIndexOf('/');
                if (separator <= 0)
                {
                    break;
                }

                current = current.Substring(0, separator);
            }

            return false;
        }

        private static string ToFullPath(string projectRoot, string assetRelativePath)
        {
            return Path.GetFullPath(Path.Combine(projectRoot, assetRelativePath.Replace('/', Path.DirectorySeparatorChar)));
        }

        internal static bool PathsEqual(string left, string right)
        {
            return string.Equals(
                NormalizePath(left),
                NormalizePath(right),
                StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizePath(string path)
        {
            return (path ?? string.Empty).Replace('\\', '/').Trim();
        }

        // ------------------------------------------------------------------ 专用场景查询（07+ 消费）

        // ticket 10：PlayMode 测试在 UTF 的 InitTestScene 里运行，无法改全局设置资产；测试用路径注入 seam 让「当前活动场景」
        // 被当作专用场景（仍走同一套路径比较/活动场景判定，不改设置资产、不写任何场景）。产品路径不设置它。
        private static string s_dedicatedScenePathOverrideForTests;

        /// <summary>当前生效的专用 ACT 场景路径：正常来自 <see cref="ActEditorSettings.ActPreviewSceneAssetPath"/>；仅测试注入时改用覆盖值。</summary>
        internal static string GetDedicatedScenePath()
        {
            return string.IsNullOrEmpty(s_dedicatedScenePathOverrideForTests)
                ? ActEditorSettings.Load().ActPreviewSceneAssetPath
                : s_dedicatedScenePathOverrideForTests;
        }

        /// <summary>测试专用路径注入：只影响专用场景判定/路径比较，不修改设置资产、不创建/切换场景。</summary>
        internal static void SetDedicatedScenePathOverrideForTests(string scenePath)
        {
            s_dedicatedScenePathOverrideForTests = string.IsNullOrEmpty(scenePath) ? null : NormalizePath(scenePath);
        }

        /// <summary>清除测试专用路径注入，恢复读取项目设置。</summary>
        internal static void ClearDedicatedScenePathOverrideForTests()
        {
            s_dedicatedScenePathOverrideForTests = null;
        }

        /// <summary>给定场景路径是否就是当前生效配置的专用 ACT 场景路径（不要求已加载）。</summary>
        public static bool IsDedicatedScenePath(string scenePath)
        {
            if (string.IsNullOrEmpty(scenePath))
            {
                return false;
            }

            return PathsEqual(scenePath, GetDedicatedScenePath());
        }

        /// <summary>给定场景是否已加载的专用 ACT 场景（排除 Preview Scene 与其它场景；不要求是活动场景）。</summary>
        public static bool IsDedicatedScene(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded || EditorSceneManager.IsPreviewScene(scene))
            {
                return false;
            }

            return IsDedicatedScenePath(scene.path);
        }

        /// <summary>取已加载的专用 ACT 场景（不要求是活动场景）；未加载返回 false。</summary>
        public static bool TryGetDedicatedScene(out Scene scene)
        {
            scene = default(Scene);
            var path = GetDedicatedScenePath();
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var candidate = SceneManager.GetSceneAt(i);
                if (!candidate.IsValid() || !candidate.isLoaded || EditorSceneManager.IsPreviewScene(candidate))
                {
                    continue;
                }

                if (PathsEqual(candidate.path, path))
                {
                    scene = candidate;
                    return true;
                }
            }

            return false;
        }

        /// <summary>专用 ACT 场景是否已加载（不要求是活动场景）。</summary>
        public static bool IsDedicatedSceneLoaded => TryGetDedicatedScene(out _);

        /// <summary>取已加载且当前活动的专用 ACT 场景；未加载或不是活动场景返回 false。</summary>
        public static bool TryGetActiveDedicatedScene(out Scene scene)
        {
            if (!TryGetDedicatedScene(out scene))
            {
                return false;
            }

            var active = SceneManager.GetActiveScene();
            if (active.IsValid() && active.handle == scene.handle)
            {
                return true;
            }

            scene = default(Scene);
            return false;
        }

        /// <summary>专用 ACT 场景是否已加载且为当前活动场景（预览控件/直接目标可用性的判据）。</summary>
        public static bool IsDedicatedSceneActive => TryGetActiveDedicatedScene(out _);

        // ------------------------------------------------------------------ 启用 Build 场景列表（只读提示，不改设置）

        /// <summary>给定场景路径是否在 <see cref="EditorBuildSettings.scenes"/> 的启用条目中。</summary>
        public static bool IsSceneInEnabledBuildList(string scenePath)
        {
            if (string.IsNullOrEmpty(scenePath))
            {
                return false;
            }

            var scenes = EditorBuildSettings.scenes;
            if (scenes == null)
            {
                return false;
            }

            for (var i = 0; i < scenes.Length; i++)
            {
                var entry = scenes[i];
                if (entry != null && entry.enabled && PathsEqual(entry.path, scenePath))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>当前生效的专用场景路径是否被加入启用的 Build 场景列表。</summary>
        public static bool IsDedicatedSceneInEnabledBuildList()
        {
            return IsSceneInEnabledBuildList(GetDedicatedScenePath());
        }

        /// <summary>
        /// 专用场景在启用的 Build 场景列表中时返回可读的可见提示文案（工具不会修改 Build Settings，也不把提示当作已解决）；
        /// 否则返回 null。
        /// </summary>
        public static string GetDedicatedSceneBuildListWarning()
        {
            var path = GetDedicatedScenePath();
            if (!IsSceneInEnabledBuildList(path))
            {
                return null;
            }

            return "⚠ 专用 ACT 场景在启用的 Build 场景列表中：" + path +
                   "。它可能被打进正式构建；工具不会自动修改 Build Settings，请自行将其从启用列表移除。";
        }

        // ------------------------------------------------------------------ 进入：已加载激活 / 未加载 Single 打开 / 缺失按需创建

        /// <summary>按当前项目设置进入专用 ACT 场景（窗口「进入 ACT 预览场景」按钮使用）。</summary>
        public static bool TryEnterDedicatedScene(
            out ActPreviewSceneEntryResult result,
            out string error,
            Func<bool> confirmSaveModifiedScenes = null)
        {
            return TryEnterDedicatedScene(ActEditorSettings.Load(), out result, out error, confirmSaveModifiedScenes);
        }

        /// <summary>
        /// 按给定设置进入专用 ACT 场景：
        /// 已加载 → 只设为活动场景（不重开、不丢对象）；未加载 → 先走 Unity 标准保存确认（当前活动场景有未保存修改时），
        /// 确认后 Single 打开并激活；路径尚无资产 → 同样先确认，再按需创建空舞台（仅一个启用的透视 MainCamera，
        /// 带当前 URP 的相机数据，以及一个启用的方向光），保存并刷新导入后激活。用户取消确认时返回 false 且不改动
        /// 当前场景、未保存修改与专用场景状态；不记忆/不返回前一工作场景；不改动 Build 场景列表。
        /// </summary>
        public static bool TryEnterDedicatedScene(
            ActEditorSettings settings,
            out ActPreviewSceneEntryResult result,
            out string error,
            Func<bool> confirmSaveModifiedScenes = null)
        {
            result = default(ActPreviewSceneEntryResult);
            error = null;
            if (settings == null)
            {
                settings = ActEditorSettings.Load();
            }

            if (!TryValidateScenePath(settings.ActPreviewSceneAssetPath, out var scenePath, out error))
            {
                return false;
            }

            result.ScenePath = scenePath;

            // 已加载：只设活动场景。切活动场景不卸载/不重开任何场景，不需要保存确认。
            if (TryFindLoadedScene(scenePath, out var loaded))
            {
                if (!EnsureSceneIsActive(loaded))
                {
                    error = "无法将已加载的专用 ACT 场景设为活动场景：" + scenePath;
                    result = default(ActPreviewSceneEntryResult);
                    return false;
                }

                result.Kind = ActPreviewSceneEntryKind.Activated;
                result.Scene = loaded;
                return true;
            }

            if (!ConfirmSaveCurrentModifiedScenes(confirmSaveModifiedScenes))
            {
                error = "已取消进入专用 ACT 场景：当前场景有未保存修改，未切换场景。";
                result = default(ActPreviewSceneEntryResult);
                return false;
            }

            // 标准保存确认之后再次核对资产层：等待期间若该路径出现了非场景资产，仍不得覆盖。
            if (!TryValidateScenePath(scenePath, out var revalidated, out error))
            {
                result = default(ActPreviewSceneEntryResult);
                return false;
            }

            scenePath = revalidated;
            result.ScenePath = scenePath;

            if (IsSceneAssetAtPath(scenePath))
            {
                var opened = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                if (!opened.IsValid() || !opened.isLoaded)
                {
                    error = "打开专用 ACT 场景失败：" + scenePath;
                    result = default(ActPreviewSceneEntryResult);
                    return false;
                }

                if (!EnsureSceneIsActive(opened))
                {
                    error = "已打开专用 ACT 场景但无法设为活动场景：" + scenePath;
                    result = default(ActPreviewSceneEntryResult);
                    return false;
                }

                result.Kind = ActPreviewSceneEntryKind.Opened;
                result.Scene = opened;
                return true;
            }

            if (!TryCreateEmptyStageScene(scenePath, out var created, out error))
            {
                result = default(ActPreviewSceneEntryResult);
                return false;
            }

            if (!EnsureSceneIsActive(created))
            {
                error = "已创建专用 ACT 场景但无法设为活动场景：" + scenePath;
                result = default(ActPreviewSceneEntryResult);
                return false;
            }

            result.Kind = ActPreviewSceneEntryKind.Created;
            result.Scene = created;
            return true;
        }

        /// <summary>
        /// 保证给定场景是当前活动场景：已经活动则直接成功（NewScene/OpenScene Single 后它本来就是活动的，
        /// 此时 <see cref="EditorSceneManager.SetActiveScene"/> 会返回 false，不能当作失败）；否则切换后核对活动场景。
        /// </summary>
        private static bool EnsureSceneIsActive(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return false;
            }

            var active = SceneManager.GetActiveScene();
            if (active.IsValid() && active.handle == scene.handle)
            {
                return true;
            }

            EditorSceneManager.SetActiveScene(scene);
            active = SceneManager.GetActiveScene();
            return active.IsValid() && active.handle == scene.handle;
        }

        private static bool TryFindLoadedScene(string scenePath, out Scene scene)
        {
            scene = default(Scene);
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var candidate = SceneManager.GetSceneAt(i);
                if (!candidate.IsValid() || !candidate.isLoaded || EditorSceneManager.IsPreviewScene(candidate))
                {
                    continue;
                }

                if (PathsEqual(candidate.path, scenePath))
                {
                    scene = candidate;
                    return true;
                }
            }

            return false;
        }

        private static bool ConfirmSaveCurrentModifiedScenes(Func<bool> confirmSaveModifiedScenes)
        {
            var confirm = confirmSaveModifiedScenes ?? SaveModifiedScenesConfirmation;
            if (confirm != null)
            {
                return confirm();
            }

            return EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo();
        }

        private static bool TryCreateEmptyStageScene(string scenePath, out Scene scene, out string error)
        {
            scene = default(Scene);
            error = null;

            var projectRoot = GetProjectRoot();
            if (string.IsNullOrEmpty(projectRoot))
            {
                error = "无法确定 Unity 工程根目录，无法创建专用 ACT 场景。";
                return false;
            }

            var projectionError = ResolveCameraDataType(out var cameraDataType);
            if (projectionError != null)
            {
                error = projectionError;
                return false;
            }

            var folder = scenePath.Substring(0, scenePath.LastIndexOf('/'));
            if (!EnsureAssetFolder(folder, out error))
            {
                return false;
            }

            scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (!scene.IsValid())
            {
                error = "无法新建专用 ACT 场景。";
                return false;
            }

            if (!TryCreateStageObjects(cameraDataType, out error))
            {
                return false;
            }

            if (!EditorSceneManager.SaveScene(scene, scenePath))
            {
                error = "保存专用 ACT 场景失败：" + scenePath;
                return false;
            }

            // EditorSceneManager.SaveScene 已经把场景登记进 AssetDatabase（可直接 LoadAssetAtPath<SceneAsset>）。
            // 不要对刚保存、仍在打开的活动场景做 ForceUpdate 重导入：那会被 Unity 视为外部修改并弹出
            // 「The open scene(s) have been modified externally」模态。只有当资产尚未登记时才做一次同步导入。
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath) == null)
            {
                AssetDatabase.ImportAsset(scenePath, ImportAssetOptions.ForceSynchronousImport);
            }

            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath) == null)
            {
                error = "专用 ACT 场景已保存但尚未导入为场景资产：" + scenePath;
                return false;
            }

            return true;
        }

        /// <summary>
        /// 当前活动渲染管线若是 URP，返回需要挂到相机上的 <c>UniversalAdditionalCameraData</c> 类型；
        /// 内置管线或其它 SRP 返回 null（普通 Camera 即可）。当前是 URP 却找不到类型时返回错误文案。
        /// </summary>
        private static string ResolveCameraDataType(out Type cameraDataType)
        {
            cameraDataType = null;
            var pipeline = GraphicsSettings.currentRenderPipeline;
            if (pipeline == null)
            {
                return null;
            }

            var pipelineTypeName = pipeline.GetType().FullName ?? string.Empty;
            if (pipelineTypeName.IndexOf("Universal", StringComparison.Ordinal) < 0)
            {
                return null;
            }

            cameraDataType = FindType(UrpCameraDataTypeName, UrpRuntimeAssemblyName);
            return cameraDataType == null
                ? "当前渲染管线是 URP，但找不到 UniversalAdditionalCameraData 类型，无法创建可渲染的专用场景相机。"
                : null;
        }

        private static Type FindType(string fullName, string assemblyName)
        {
            var type = Type.GetType(fullName + ", " + assemblyName, false);
            if (type != null)
            {
                return type;
            }

            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (var i = 0; i < assemblies.Length; i++)
            {
                var candidate = assemblies[i].GetType(fullName, false);
                if (candidate != null)
                {
                    return candidate;
                }
            }

            return null;
        }

        private static bool TryCreateStageObjects(Type cameraDataType, out string error)
        {
            error = null;
            try
            {
                var cameraObject = new GameObject(CameraObjectName);
                cameraObject.tag = "MainCamera";
                cameraObject.transform.position = new Vector3(0f, 1f, -10f);
                var camera = cameraObject.AddComponent<Camera>();
                camera.orthographic = false;
                camera.enabled = true;
                if (cameraDataType != null)
                {
                    var cameraData = cameraObject.AddComponent(cameraDataType);
                    if (cameraData == null)
                    {
                        error = "无法为专用 ACT 场景相机添加 URP 相机数据。";
                        return false;
                    }
                }

                var lightObject = new GameObject(DirectionalLightObjectName);
                lightObject.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
                var light = lightObject.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 1f;
                light.enabled = true;
            }
            catch (Exception exception)
            {
                error = "创建专用 ACT 场景的相机/方向光失败：" + exception.Message;
                return false;
            }

            return true;
        }

        private static bool EnsureAssetFolder(string folder, out string error)
        {
            error = null;
            if (AssetDatabase.IsValidFolder(folder))
            {
                return true;
            }

            var parts = folder.Split('/');
            if (parts.Length < 2 || !string.Equals(parts[0], "Assets", StringComparison.Ordinal))
            {
                error = "专用 ACT 场景目录必须位于 Assets/ 下：" + folder;
                return false;
            }

            var current = "Assets";
            for (var i = 1; i < parts.Length; i++)
            {
                var next = current + "/" + parts[i];
                if (AssetDatabase.IsValidFolder(next))
                {
                    current = next;
                    continue;
                }

                var projectRoot = GetProjectRoot();
                if (!string.IsNullOrEmpty(projectRoot) && File.Exists(ToFullPath(projectRoot, next)))
                {
                    error = "无法创建专用 ACT 场景目录（已存在同名文件）：" + next;
                    return false;
                }

                if (!string.IsNullOrEmpty(AssetDatabase.CreateFolder(current, parts[i])) && AssetDatabase.IsValidFolder(next))
                {
                    current = next;
                    continue;
                }

                error = "无法创建专用 ACT 场景目录：" + next;
                return false;
            }

            return true;
        }
    }
}
