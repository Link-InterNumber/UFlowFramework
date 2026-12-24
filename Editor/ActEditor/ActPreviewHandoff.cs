using System;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>预览源类型：工作场景对象或 Prefab 资产。Kind of preview source.</summary>
    public enum ActPreviewSourceKind
    {
        None = 0,
        SceneObject = 1,
        PrefabAsset = 2
    }

    /// <summary>
    /// Play 模式预览的交接快照：把「当前 Act 的数据副本 + 预览源定位信息 + 循环/速度」写入 <see cref="SessionState"/>，使进入 Play
    /// 模式（工程启用了进入 Play 时的域重载，托管引用会丢失）后还能恢复隔离预览，并在退出 Play 后重建 EditMode 预览。
    /// 只保存只读快照（Act 的 JSON、源的 GlobalObjectId / 资产路径），不修改 Act 资产与工作场景。按窗口实例 id 归属，
    /// 多窗口各自保留自己的交接，互不覆盖。
    /// Hand-off snapshot across the Play-mode domain reload: read-only Act data copy + source locator + loop/speed, owned
    /// per window instance so multiple windows do not overwrite each other.
    /// </summary>
    public sealed class ActPreviewHandoff
    {
        private const string Root = "UFlow.ActEditor.PreviewHandoff.";

        private static string Key(int ownerId, string name)
        {
            return Root + ownerId + "." + name;
        }

        /// <summary>交接快照的资产文件名。Asset path of the opened Act asset (may be empty for in-memory tests).</summary>
        public string AssetPath { get; private set; }

        /// <summary>Act 的只读 JSON 快照（<see cref="EditorJsonUtility.ToJson(UnityEngine.Object)"/>）；恢复时反序列化到内存副本，绝不写回资产。</summary>
        public string ActJson { get; private set; }

        /// <summary>预览源类型。Source kind.</summary>
        public ActPreviewSourceKind SourceKind { get; private set; }

        /// <summary>Prefab 资产的工程路径（SourceKind == PrefabAsset 时）。Prefab asset path.</summary>
        public string SourceAssetPath { get; private set; }

        /// <summary>场景对象的 <see cref="GlobalObjectId"/> 字符串（SourceKind == SceneObject 时）。Scene object locator.</summary>
        public string SourceGid { get; private set; }

        /// <summary>场景对象所在场景路径（无保存路径的未命名场景为空）。Scene path of the source object.</summary>
        public string SourceScenePath { get; private set; }

        /// <summary>场景对象根名（GlobalObjectId 解析失败时的兜底）。Source root object name fallback.</summary>
        public string SourceName { get; private set; }

        /// <summary>场景对象最顶层根对象名（GlobalObjectId 在未保存场景中无效时的兜底）。Top-level root name fallback.</summary>
        public string SourceRootName { get; private set; }

        /// <summary>场景对象相对根的层级路径（不含根名，如 "Weapon/Blade"；根对象为空串）。Relative hierarchy path below the root.</summary>
        public string SourceChildPath { get; private set; }

        /// <summary>场景对象在其所在场景根列表中的索引（根索引兜底）。Root index fallback.</summary>
        public int SourceRootIndex { get; private set; } = -1;

        /// <summary>预览循环开关。Loop flag.</summary>
        public bool Loop { get; private set; }

        /// <summary>预览速度倍率。Speed multiplier.</summary>
        public float Speed { get; private set; }

        /// <summary>本次交接是否由「Play 模式预览」按钮主动发起（false 表示只是随 Unity Play 挂起）。Whether Play was requested by this window.</summary>
        public bool PlayRequested { get; private set; }

        /// <summary>指定窗口是否还有待处理/进行中的 Play 模式预览交接。Whether a hand-off is pending for the owner window.</summary>
        public static bool HasPending(int ownerId = 0)
        {
            return SessionState.GetBool(Key(ownerId, "Pending"), false);
        }

        /// <summary>指定窗口的 Play 模式隔离预览是否已在 Play 域启动。Whether the Play-mode host was launched for the owner.</summary>
        public static bool WasLaunched(int ownerId = 0)
        {
            return SessionState.GetBool(Key(ownerId, "Launched"), false);
        }

        /// <summary>指定窗口的交接是否由「Play 模式预览」按钮发起。Whether Play was requested from the preview button.</summary>
        public static bool WasPlayRequested(int ownerId = 0)
        {
            return SessionState.GetBool(Key(ownerId, "PlayRequested"), false);
        }

        /// <summary>标记 Play 模式内的隔离预览已启动（或清除）。</summary>
        public static void MarkLaunched(int ownerId, bool launched)
        {
            SessionState.SetBool(Key(ownerId, "Launched"), launched);
        }

        /// <summary>从当前 Act 与预览源捕获只读交接快照（不修改任何资产/场景对象）。</summary>
        public static ActPreviewHandoff Capture(ActAsset asset, GameObject source, ActPreviewSourceKind sourceKind, bool loop, float speed)
        {
            var handoff = new ActPreviewHandoff
            {
                AssetPath = asset == null ? string.Empty : AssetDatabase.GetAssetPath(asset),
                ActJson = asset == null ? string.Empty : EditorJsonUtility.ToJson(asset),
                SourceKind = sourceKind,
                Loop = loop,
                Speed = speed
            };

            if (source != null)
            {
                if (sourceKind == ActPreviewSourceKind.PrefabAsset)
                {
                    handoff.SourceAssetPath = AssetDatabase.GetAssetPath(source);
                }
                else
                {
                    handoff.SourceScenePath = source.scene.IsValid() ? source.scene.path : string.Empty;
                    handoff.SourceName = source.name;
                    handoff.SourceRootIndex = -1;
                    var chain = new System.Collections.Generic.List<string>();
                    var cursor = source.transform;
                    while (cursor != null)
                    {
                        chain.Add(cursor.name);
                        cursor = cursor.parent;
                    }

                    chain.Reverse();
                    if (chain.Count > 0)
                    {
                        handoff.SourceRootName = chain[0];
                        handoff.SourceChildPath = chain.Count > 1 ? string.Join("/", chain.GetRange(1, chain.Count - 1).ToArray()) : string.Empty;
                    }

                    if (source.scene.IsValid())
                    {
                        var roots = source.scene.GetRootGameObjects();
                        for (var i = 0; i < roots.Length; i++)
                        {
                            if (ReferenceEquals(roots[i], source.transform.root.gameObject))
                            {
                                handoff.SourceRootIndex = i;
                                break;
                            }
                        }
                    }

                    try
                    {
                        handoff.SourceGid = GlobalObjectId.GetGlobalObjectIdSlow(source).ToString();
                    }
                    catch (Exception)
                    {
                        handoff.SourceGid = string.Empty;
                    }

                    // 未保存的未命名场景中 GlobalObjectId 会退化成全零（无法解析）；此时留空，走根名/层级路径兜底。
                    if (handoff.SourceGid != null && handoff.SourceGid.Contains("00000000000000000000000000000000"))
                    {
                        handoff.SourceGid = string.Empty;
                    }
                }
            }

            return handoff;
        }

        /// <summary>写入 <see cref="SessionState"/>（Pending=true，Launched=false，按 ownerId 归属）。</summary>
        public void SaveAsPending(int ownerId = 0, bool playRequested = false)
        {
            PlayRequested = playRequested;
            SessionState.SetString(Key(ownerId, "AssetPath"), AssetPath ?? string.Empty);
            SessionState.SetString(Key(ownerId, "ActJson"), ActJson ?? string.Empty);
            SessionState.SetInt(Key(ownerId, "SourceKind"), (int)SourceKind);
            SessionState.SetString(Key(ownerId, "SourceAssetPath"), SourceAssetPath ?? string.Empty);
            SessionState.SetString(Key(ownerId, "SourceGid"), SourceGid ?? string.Empty);
            SessionState.SetString(Key(ownerId, "SourceScenePath"), SourceScenePath ?? string.Empty);
            SessionState.SetString(Key(ownerId, "SourceName"), SourceName ?? string.Empty);
            SessionState.SetString(Key(ownerId, "SourceRootName"), SourceRootName ?? string.Empty);
            SessionState.SetString(Key(ownerId, "SourceChildPath"), SourceChildPath ?? string.Empty);
            SessionState.SetInt(Key(ownerId, "SourceRootIndex"), SourceRootIndex);
            SessionState.SetBool(Key(ownerId, "Loop"), Loop);
            SessionState.SetFloat(Key(ownerId, "Speed"), Speed);
            SessionState.SetBool(Key(ownerId, "PlayRequested"), playRequested);
            SessionState.SetBool(Key(ownerId, "Launched"), false);
            SessionState.SetBool(Key(ownerId, "Pending"), true);
        }

        /// <summary>从 <see cref="SessionState"/> 读取指定窗口的快照；没有待处理交接时返回 null。</summary>
        public static ActPreviewHandoff Load(int ownerId = 0)
        {
            if (!SessionState.GetBool(Key(ownerId, "Pending"), false))
            {
                return null;
            }

            return new ActPreviewHandoff
            {
                AssetPath = SessionState.GetString(Key(ownerId, "AssetPath"), string.Empty),
                ActJson = SessionState.GetString(Key(ownerId, "ActJson"), string.Empty),
                SourceKind = (ActPreviewSourceKind)SessionState.GetInt(Key(ownerId, "SourceKind"), 0),
                SourceAssetPath = SessionState.GetString(Key(ownerId, "SourceAssetPath"), string.Empty),
                SourceGid = SessionState.GetString(Key(ownerId, "SourceGid"), string.Empty),
                SourceScenePath = SessionState.GetString(Key(ownerId, "SourceScenePath"), string.Empty),
                SourceName = SessionState.GetString(Key(ownerId, "SourceName"), string.Empty),
                SourceRootName = SessionState.GetString(Key(ownerId, "SourceRootName"), string.Empty),
                SourceChildPath = SessionState.GetString(Key(ownerId, "SourceChildPath"), string.Empty),
                SourceRootIndex = SessionState.GetInt(Key(ownerId, "SourceRootIndex"), -1),
                Loop = SessionState.GetBool(Key(ownerId, "Loop"), false),
                Speed = SessionState.GetFloat(Key(ownerId, "Speed"), 1f),
                PlayRequested = SessionState.GetBool(Key(ownerId, "PlayRequested"), false)
            };
        }

        /// <summary>清除指定窗口的交接标志（Pending/Launched/PlayRequested）。不清 Act/源数据键。</summary>
        public static void ClearPendingFlags(int ownerId = 0)
        {
            SessionState.SetBool(Key(ownerId, "Pending"), false);
            SessionState.SetBool(Key(ownerId, "Launched"), false);
            SessionState.SetBool(Key(ownerId, "PlayRequested"), false);
        }

        /// <summary>清除指定窗口的全部交接键。</summary>
        public static void ClearAll(int ownerId = 0)
        {
            ClearPendingFlags(ownerId);
            SessionState.SetString(Key(ownerId, "AssetPath"), string.Empty);
            SessionState.SetString(Key(ownerId, "ActJson"), string.Empty);
            SessionState.SetInt(Key(ownerId, "SourceKind"), 0);
            SessionState.SetString(Key(ownerId, "SourceAssetPath"), string.Empty);
            SessionState.SetString(Key(ownerId, "SourceGid"), string.Empty);
            SessionState.SetString(Key(ownerId, "SourceScenePath"), string.Empty);
            SessionState.SetString(Key(ownerId, "SourceName"), string.Empty);
            SessionState.SetString(Key(ownerId, "SourceRootName"), string.Empty);
            SessionState.SetString(Key(ownerId, "SourceChildPath"), string.Empty);
            SessionState.SetInt(Key(ownerId, "SourceRootIndex"), -1);
            SessionState.SetBool(Key(ownerId, "Loop"), false);
            SessionState.SetFloat(Key(ownerId, "Speed"), 1f);
        }

        /// <summary>
        /// 解析交接的 Act：优先按资产路径加载原资产；否则（内存 Act / 资产暂时不可用）把 JSON 快照反序列化为一个隐藏的内存副本
        /// （<paramref name="transient"/> = true，调用方负责销毁）。绝不修改原 Act 资产。
        /// </summary>
        public ActAsset ResolveAsset(out bool transient)
        {
            transient = false;
            if (!string.IsNullOrEmpty(AssetPath))
            {
                var loaded = AssetDatabase.LoadAssetAtPath<ActAsset>(AssetPath);
                if (loaded != null)
                {
                    return loaded;
                }
            }

            if (string.IsNullOrEmpty(ActJson))
            {
                return null;
            }

            var asset = ScriptableObject.CreateInstance<ActAsset>();
            asset.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                EditorJsonUtility.FromJsonOverwrite(ActJson, asset);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ActPreviewHandoff] 恢复 Act 快照失败：" + exception.Message);
                UnityEngine.Object.DestroyImmediate(asset);
                return null;
            }

            transient = true;
            return asset;
        }

        /// <summary>
        /// 在 EditMode 或 Play 模式下重新定位预览源：Prefab 资产按路径加载；场景对象优先用 GlobalObjectId（在 Play 模式解析到的是
        /// 工作场景的运行时副本中的对象），失败时按场景路径 + 根对象名兜底。找不到返回 null。
        /// </summary>
        public GameObject ResolveSource()
        {
            if (SourceKind == ActPreviewSourceKind.PrefabAsset)
            {
                return string.IsNullOrEmpty(SourceAssetPath) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(SourceAssetPath);
            }

            if (SourceKind != ActPreviewSourceKind.SceneObject)
            {
                return null;
            }

            GameObject resolved = null;
            if (!string.IsNullOrEmpty(SourceGid))
            {
                try
                {
                    var parsed = default(GlobalObjectId);
                    if (GlobalObjectId.TryParse(SourceGid, out parsed))
                    {
                        resolved = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(parsed) as GameObject;
                    }
                }
                catch (Exception)
                {
                    resolved = null;
                }
            }

            if (resolved == null)
            {
                resolved = FindSceneObjectFallback();
            }

            if (resolved != null && !resolved.scene.IsValid())
            {
                resolved = null;
            }

            return resolved;
        }

        /// <summary>
        /// GlobalObjectId 解析失败（典型：未保存的未命名场景中 GID 退化为全零）时，按层级路径/根索引/根名在已加载场景中重新定位源：
        /// 先找场景路径匹配的已保存场景；Play 模式下扫描所有已加载场景（运行时副本路径/名称可能变化），最后按对象名兜底。
        /// </summary>
        private GameObject FindSceneObjectFallback()
        {
            var rootName = string.IsNullOrEmpty(SourceRootName) ? SourceName : SourceRootName;
            if (string.IsNullOrEmpty(rootName) && SourceRootIndex < 0 && string.IsNullOrEmpty(SourceName))
            {
                return null;
            }

            var preferred = default(Scene);
            if (!string.IsNullOrEmpty(SourceScenePath))
            {
                preferred = SceneManager.GetSceneByPath(SourceScenePath);
            }

            if (preferred.IsValid() && preferred.isLoaded)
            {
                var preferredResult = FindInScene(preferred, rootName);
                if (preferredResult != null)
                {
                    return preferredResult;
                }
            }

            var sceneCount = SceneManager.sceneCount;
            for (var i = 0; i < sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.IsValid() || !scene.isLoaded || scene == preferred || EditorSceneManager.IsPreviewScene(scene))
                {
                    continue;
                }

                var result = FindInScene(scene, rootName);
                if (result != null)
                {
                    return result;
                }
            }

            // 最后的兜底：按对象名在已加载的非预览场景对象里找（覆盖根名/索引都不可用的极端情况）。
            if (!string.IsNullOrEmpty(SourceName))
            {
                var all = Resources.FindObjectsOfTypeAll<GameObject>();
                for (var i = 0; i < all.Length; i++)
                {
                    var candidate = all[i];
                    if (candidate == null || candidate.name != SourceName || EditorUtility.IsPersistent(candidate))
                    {
                        continue;
                    }

                    var candidateScene = candidate.scene;
                    if (!candidateScene.IsValid() || !candidateScene.isLoaded || EditorSceneManager.IsPreviewScene(candidateScene))
                    {
                        continue;
                    }

                    return candidate;
                }
            }

            return null;
        }

        private GameObject FindInScene(Scene scene, string rootName)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return null;
            }

            var roots = scene.GetRootGameObjects();
            if (SourceRootIndex >= 0 && SourceRootIndex < roots.Length)
            {
                var indexed = roots[SourceRootIndex];
                if (indexed != null && (string.IsNullOrEmpty(rootName) || indexed.name == rootName))
                {
                    var resolved = ResolveChild(indexed);
                    if (resolved != null)
                    {
                        return resolved;
                    }
                }
            }

            if (string.IsNullOrEmpty(rootName))
            {
                return null;
            }

            for (var i = 0; i < roots.Length; i++)
            {
                var root = roots[i];
                if (root == null || root.name != rootName)
                {
                    continue;
                }

                var resolved = ResolveChild(root);
                if (resolved != null)
                {
                    return resolved;
                }
            }

            return null;
        }

        private GameObject ResolveChild(GameObject root)
        {
            if (root == null)
            {
                return null;
            }

            if (string.IsNullOrEmpty(SourceChildPath))
            {
                return root;
            }

            var child = root.transform.Find(SourceChildPath);
            return child != null ? child.gameObject : null;
        }

        /// <summary>解析后的源的类型识别：持久 Prefab 资产 → PrefabAsset；场景对象 → SceneObject。</summary>
        public static ActPreviewSourceKind ClassifySource(GameObject source)
        {
            if (source == null)
            {
                return ActPreviewSourceKind.None;
            }

            var assetPath = AssetDatabase.GetAssetPath(source);
            if (!string.IsNullOrEmpty(assetPath) || EditorUtility.IsPersistent(source))
            {
                return ActPreviewSourceKind.PrefabAsset;
            }

            return source.scene.IsValid() ? ActPreviewSourceKind.SceneObject : ActPreviewSourceKind.None;
        }
    }
}
