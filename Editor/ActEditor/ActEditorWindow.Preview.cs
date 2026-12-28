using System;
using System.Collections.Generic;
using System.Globalization;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// ActEditorWindow 的隔离预览 UI 与生命周期接线：工具条预览控制（目标选择、播放/暂停/停止、循环、速度、时间、Play 模式预览）、
    /// 时间轴下方可折叠的预览事件日志、真实编辑器时钟驱动（<c>EditorApplication.update</c>）、Play 模式交接与退出后恢复。
    /// 窗口不再内嵌预览图像、不创建预览 RenderTexture，也不在窗口打开时自动建立临时预览场景；预览直接驱动专用场景里的真实目标。
    /// 真正的状态机/内核驱动在 <see cref="ActPreviewController"/>（不依赖 VisualElement，可自动化测试）；这里只做绑定。
    /// </summary>
    public sealed partial class ActEditorWindow
    {
        private const string PreviewLoopSessionKey = "UFlow.ActEditor.Preview.Loop";
        private const string PreviewSpeedSessionKey = "UFlow.ActEditor.Preview.Speed";
        // 展开时日志区的高度占中间列的比例上限：窗口压矮时也优先保证时间轴与右栏可用。
        private const float PreviewLogExpandedRatio = 0.26f;
        private const float PreviewLogScrollMinHeight = 68f;
        private const float PreviewLogScrollMaxHeight = 186f;

        private ActPreviewController _preview;
        private ObjectField _previewTargetField;
        private Button _previewClearTargetButton;
        private Button _previewPlayButton;
        private Button _previewPauseButton;
        private Button _previewStopButton;
        private Button _previewPlayModeButton;
        private Toggle _previewLoopToggle;
        private FloatField _previewSpeedField;
        private Label _previewTimeLabel;
        private Label _previewStatusLabel;
        private VisualElement _previewLogPanel;
        private Button _previewLogToggleButton;
        private ScrollView _previewLogScroll;
        private Label _previewLogCountLabel;
        private Button _previewClearLogButton;
        private int _syncedPreviewLogVersion = -1;
        private bool _previewLogExpanded;

        private bool _previewClockAttached;
        private double _lastPreviewClock;
        private bool _previewRefreshing;
        private int _syncedPreviewProblemHash = int.MinValue;

        // ---- Play 模式直接预览（ticket 10） ----
        private IActPlayEntry _playEntry;
        private bool _previewEntryPending;
        private bool _playDomainInitialized;
        // 进入/退出 Play 的域重载会触发窗口 OnDisable/OnDestroy；此时不能当作用户关窗（不得清跨域 handoff 键）。
        private static bool s_playModeTransitionInProgress;

        /// <summary>
        /// 测试注入的 Play 入口/退出 seam（EditMode 测试用 fake 验证「结束还原 → 保存提示 → 捕获身份 → 请求进入」顺序、
        /// 取消与退出；不在 NUnit 中触发真实保存模态或真实 Play）。产品默认使用 <see cref="UnityActPlayEntry"/>。
        /// </summary>
        internal IActPlayEntry PlayEntry
        {
            get { return _playEntry ?? (_playEntry = new UnityActPlayEntry()); }
            set { _playEntry = value; }
        }

        // ---- 专用 ACT 场景入口与路径设置（06） ----
        private Button _enterPreviewSceneButton;
        private Button _previewSceneSettingsButton;
        private VisualElement _previewSceneSettingsRow;
        private TextField _previewScenePathField;
        private Button _applyPreviewScenePathButton;
        private Label _previewScenePathError;
        private Label _previewScenePathLabel;
        private Label _previewSceneStateLabel;
        private Label _previewSceneBuildWarning;
        private bool _previewSceneSettingsExpanded;
        private bool _dedicatedSceneEventsHooked;
        private double _nextDedicatedSceneBarRefresh;
        private const float DedicatedSceneBarRefreshInterval = 0.25f;

        // ------------------------------------------------------------------ 生命周期接线

        private void EnsurePreviewController()
        {
            if (_preview != null)
            {
                return;
            }

            _preview = new ActPreviewController();
            _preview.SetLoop(SessionState.GetBool(PreviewLoopSessionKey, false));
            _preview.SetSpeed(SessionState.GetFloat(PreviewSpeedSessionKey, 1f));
            _preview.Changed += OnPreviewChanged;
            // 窗口打开不切场景、不建场景；控制器只读判断当前活动场景是否为专用 ACT 场景。
        }

        private void AttachPreviewClock()
        {
            if (_previewClockAttached)
            {
                return;
            }

            _previewClockAttached = true;
            _lastPreviewClock = EditorApplication.timeSinceStartup;
            EditorApplication.update += OnEditorUpdate;
        }

        private void DetachPreviewClock()
        {
            if (!_previewClockAttached)
            {
                return;
            }

            _previewClockAttached = false;
            EditorApplication.update -= OnEditorUpdate;
        }

        private void OnEditorUpdate()
        {
            if (_preview == null)
            {
                return;
            }

            var now = EditorApplication.timeSinceStartup;
            var delta = _lastPreviewClock <= 0.0 ? 0f : (float)(now - _lastPreviewClock);
            _lastPreviewClock = now;
            if (delta < 0f || delta > 0.5f || float.IsNaN(delta))
            {
                delta = 0f;
            }

            _preview.EditorUpdate(delta);
            RefreshDedicatedSceneBarIfDue();
        }

        private void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            // ticket 10 真实 Play 域状态机：进入前结束/还原 EditMode 轮并抓 GID；Play 域用真实 ActRunner/PlayerLoop 驱动
            // 当前活动专用场景里的真实对象；退出时统一清理、归零，按 GID 恢复仍存在的同一目标。不建克隆/临时场景/相机。
            switch (change)
            {
                case PlayModeStateChange.ExitingEditMode:
                    s_playModeTransitionInProgress = true;
                    HandleExitingEditMode();
                    break;
                case PlayModeStateChange.EnteredPlayMode:
                    s_playModeTransitionInProgress = false;
                    EnterPlayDomainPreview();
                    break;
                case PlayModeStateChange.ExitingPlayMode:
                    s_playModeTransitionInProgress = true;
                    ExitPlayDomainPreview();
                    break;
                case PlayModeStateChange.EnteredEditMode:
                    s_playModeTransitionInProgress = false;
                    RestoreAfterPlayToEditMode();
                    break;
            }

            RefreshPreviewControls();
        }

        /// <summary>
        /// Unity 自带 Play 入口（不含窗口按钮路径——它已在弹保存提示前完成同样的结束/还原/捕获）：
        /// 进入 Play 的边界先结束并还原仍在进行的 EditMode 轮（含自然播完未停止），再捕获目标 GID 写 handoff。
        /// 不弹工具自己的保存框、不调用控制器 Play()、不建/移/关任何场景。
        /// </summary>
        private void HandleExitingEditMode()
        {
            if (_preview == null || _preview.IsDisposed)
            {
                return;
            }

            if (_preview.IsPlayDomain)
            {
                // 窗口按钮路径：保存提示前已结束并还原 EditMode 轮、写 entry handoff、请求 EnterPlaymode；不重复。
                return;
            }

            _preview.SyncDedicatedSceneState();
            _preview.EnterPlay();
            ActPreviewPlayIdentity.TryWriteEntryHandoff(_preview.Target);
            ActPreviewPlayIdentity.ClearReturnHandoff();
            RefreshPreviewAfterCloseout();
        }

        /// <summary>
        /// 进入 Play 域后的接管（域重载后的新窗口 OnEnable 与 <c>EnteredPlayMode</c> 都幂等调用）：
        /// 控制器切到 Play 域，按 entry handoff 的 GID + 专用场景路径解析并校验「仍是同一个对象」后保留目标；否则清空。
        /// 只选目标，不自动播放、不取基线、不建临时对象/场景。活动场景不是专用场景时控件按门禁不可用，不驱动任何对象。
        /// </summary>
        private void EnterPlayDomainPreview()
        {
            if (_preview == null || _preview.IsDisposed)
            {
                return;
            }

            if (!_preview.IsPlayDomain)
            {
                _preview.EnterPlay();
            }

            if (!_playDomainInitialized)
            {
                _playDomainInitialized = true;
                _preview.SyncDedicatedSceneState();
                var gid = string.Empty;
                var scenePath = string.Empty;
                if (ActPreviewPlayIdentity.TryReadEntryHandoff(out gid, out scenePath))
                {
                    if (ActPreviewPlayIdentity.TryResolve(gid, scenePath, out var target, out var reason))
                    {
                        if (!_preview.SetTarget(target))
                        {
                            _preview.ClearTarget();
                            if (_feedbackLabel != null)
                            {
                                ShowFeedback("进入 Play 后无法保留原预览目标：" + (_preview.LastActionMessage ?? reason), true);
                            }
                        }
                    }
                    else
                    {
                        _preview.ClearTarget();
                        if (_feedbackLabel != null)
                        {
                            ShowFeedback("进入 Play 后原预览目标未保留：" + reason, false);
                        }
                    }
                }

                ActPreviewPlayIdentity.ClearEntryHandoff();
                ActPreviewPlayIdentity.ClearReturnHandoff();
            }

            RefreshPreviewAfterCloseout();
        }

        /// <summary>
        /// 退出 Play 的统一收口（窗口按钮 <see cref="OnPreviewPlayModeClicked"/>、Unity 自带停止按钮或菜单等所有退出方式在
        /// <c>ExitingPlayMode</c> 先到这里）：先抓当前 Play 目标的 GID（若有效）写 return handoff；再走控制器
        /// <see cref="ActPreviewController.ExitPlay"/>（不发 RestoreBaseline：Unity 自己回滚场景），停会话、清理临时
        /// Runner/预览回调、时间归 0、清日志、不保留悬空运行时引用；不自动重播、不把 Play 结果带回 EditMode。
        /// </summary>
        private void ExitPlayDomainPreview()
        {
            if (_preview == null || _preview.IsDisposed)
            {
                return;
            }

            var target = _preview.Target;
            if (target != null && _preview.IsDedicatedSceneActive)
            {
                ActPreviewPlayIdentity.TryWriteReturnHandoff(target);
            }
            else
            {
                ActPreviewPlayIdentity.ClearReturnHandoff();
            }

            _preview.ExitPlay(false);
            ActPreviewPlayIdentity.ClearEntryHandoff();
            _playDomainInitialized = false;
            RefreshPreviewAfterCloseout();
        }

        /// <summary>
        /// 回到 EditMode（<c>EnteredEditMode</c> 或退出 Play 域重载后的新窗口 OnEnable）：按 return handoff 的 GID 解析并
        /// 校验退出后仍存在的同一对象 → 保留目标（SetTarget，只选不播、不取基线）；已不存在/被同名新实例替换/场景不符 → 清空。
        /// 消费并清空 handoff 键；不套快照还原、不写目标、不把 Play 计算结果带回来。
        /// </summary>
        private void RestoreAfterPlayToEditMode()
        {
            if (_preview == null || _preview.IsDisposed)
            {
                return;
            }

            if (_preview.IsPlayDomain)
            {
                // 兜底：绝不在 EditMode 保留 Play 域状态；不套快照还原。
                _preview.ExitPlay(false);
            }

            _playDomainInitialized = false;
            var gid = string.Empty;
            var scenePath = string.Empty;
            var hasReturn = ActPreviewPlayIdentity.TryReadReturnHandoff(out gid, out scenePath);
            ActPreviewPlayIdentity.ClearHandoff();
            _preview.ClearTarget();

            var message = "已退出 Play 模式预览。";
            var isWarning = false;
            if (hasReturn)
            {
                if (ActPreviewPlayIdentity.TryResolve(gid, scenePath, out var target, out var reason))
                {
                    _preview.SyncDedicatedSceneState();
                    if (_preview.SetTarget(target))
                    {
                        message = "已退出 Play 模式预览：仍存在的同一目标已保留（" + target.name + "）。";
                    }
                    else
                    {
                        message = "已退出 Play 模式预览：目标未保留（" + (_preview.LastActionMessage ?? "目标不在当前活动专用场景中") + "）。";
                        isWarning = true;
                    }
                }
                else
                {
                    message = "已退出 Play 模式预览：" + reason;
                    isWarning = true;
                }
            }

            if (_previewTargetField != null)
            {
                _previewTargetField.SetValueWithoutNotify(_preview.Target);
            }

            _playheadTime = 0f;
            if (_timelineCanvas != null)
            {
                _timelineCanvas.PlayheadTime = 0f;
                _timelineCanvas.Refresh();
            }

            if (_rulerCanvas != null)
            {
                _rulerCanvas.PlayheadTime = 0f;
                _rulerCanvas.Refresh();
            }

            UpdatePlayheadLabel(_session != null && _session.CurrentAsset != null ? _session.CurrentAsset.Duration : 0f);
            ShowFeedback(message, isWarning);
            RefreshPreviewControls();
            RefreshPreviewLog();
            RefreshDedicatedSceneBar();
        }

        /// <summary>窗口 OnEnable（含 Play 域重载后的新窗口）的域对齐；幂等。普通打开窗口不会恢复旧目标或切场景。</summary>
        private void InitializePreviewAfterEnable()
        {
            if (_preview == null || _preview.IsDisposed)
            {
                return;
            }

            if (Application.isPlaying)
            {
                EnterPlayDomainPreview();
                return;
            }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                // 正在进入 Play 的过渡中：等 EnteredPlayMode 接管，不提前清掉 entry handoff。
                return;
            }

            var gid = string.Empty;
            var scenePath = string.Empty;
            if (ActPreviewPlayIdentity.TryReadReturnHandoff(out gid, out scenePath))
            {
                RestoreAfterPlayToEditMode();
            }
            else
            {
                // 普通打开/重新启用窗口：清掉可能残留的 Play handoff，不恢复旧目标。
                ActPreviewPlayIdentity.ClearHandoff();
            }
        }

        /// <summary>
        /// 窗口 OnDisable 中的预览清理：关闭窗口、脚本重载、进入/退出 Play 的域重载时统一结束并还原本轮、释放临时 Runner 与订阅。
        /// 进入/退出 Play 的域重载触发的 OnDisable 不能当作用户关窗：保留跨域 handoff 键（供新域窗口/回到 EditMode 使用），
        /// 只释放旧域控制器（此时模型已无未结束轮/基线，不发快照重放）。用户真正关窗则清空 handoff 键。
        /// </summary>
        private void CleanupPreviewOnDisable()
        {
            DetachPreviewClock();

            if (_preview == null)
            {
                return;
            }

            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            _preview.Changed -= OnPreviewChanged;
            if (s_playModeTransitionInProgress)
            {
                // 域重载（进入/退出 Play）：旧域控制器随窗口/域销毁；保留跨域 handoff 键，不当作关窗。
                _preview.Dispose();
            }
            else
            {
                // 关窗/OnDisable 走显式 CloseWindow 收口（结束并还原、清理临时设施、时间 0、清目标；保留 Act 交会话），
                // 随后 Dispose 再做一次无条件幂等兜底清理。即使模型认为已无轮无目标，Dispose 仍会释放残留设施。
                _preview.CloseWindow();
                _preview.Dispose();
                ActPreviewPlayIdentity.ClearHandoff();
            }

            _previewEntryPending = false;
            _playDomainInitialized = false;
            _preview = null;
            _previewLogPanel = null;
            _previewLogToggleButton = null;
            _previewLogScroll = null;
            _previewLogCountLabel = null;
            _previewClearLogButton = null;
        }

        private void OnPreviewDestroy()
        {
            UnregisterDedicatedSceneEvents();
            DetachPreviewClock();
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            if (_preview != null)
            {
                _preview.Changed -= OnPreviewChanged;
                if (s_playModeTransitionInProgress)
                {
                    _preview.Dispose();
                }
                else
                {
                    _preview.CloseWindow();
                    _preview.Dispose();
                }

                _preview = null;
            }

            if (!s_playModeTransitionInProgress)
            {
                ActPreviewPlayIdentity.ClearHandoff();
            }

            _previewEntryPending = false;
            _playDomainInitialized = false;
        }

        private void OnPreviewChanged()
        {
            if (_preview == null || _previewRefreshing)
            {
                return;
            }

            _previewRefreshing = true;
            try
            {
                SyncPlayheadFromPreview();
                var problemHash = ComputePreviewProblemHash(_preview);
                if (problemHash != _syncedPreviewProblemHash)
                {
                    _syncedPreviewProblemHash = problemHash;
                    // 预览会话新发现了问题（带目标校验 Error、资源加载失败、运行期被禁用节点）：合并到窗口校验列表，
                    // 让时间轴红标、校验摘要与属性面板同步显示。
                    RefreshValidation();
                }

                RefreshPreviewControls();
                if (_preview.LogVersion != _syncedPreviewLogVersion)
                {
                    RefreshPreviewLog();
                }
            }
            finally
            {
                _previewRefreshing = false;
            }
        }

        /// <summary>预览会话问题列表的廉价摘要：问题数量/定位/文案变化时哈希改变（不分配）。</summary>
        private static int ComputePreviewProblemHash(ActPreviewController preview)
        {
            if (preview == null)
            {
                return 0;
            }

            var problems = preview.Problems;
            var hash = 17;
            hash = hash * 31 + problems.Count;
            for (var i = 0; i < problems.Count; i++)
            {
                var problem = problems[i];
                hash = hash * 31 + problem.TrackIndex;
                hash = hash * 31 + problem.NodeIndex;
                hash = hash * 31 + (int)problem.Scope;
                hash = hash * 31 + (int)problem.Severity;
                hash = hash * 31 + (problem.Message == null ? 0 : problem.Message.GetHashCode());
            }

            return hash;
        }

        private void SyncPlayheadFromPreview()
        {
            if (_preview == null || _timelineCanvas == null)
            {
                return;
            }

            var time = _preview.Time;
            if (float.IsNaN(time) || Mathf.Abs(time - _playheadTime) < 1e-4f)
            {
                return;
            }

            _playheadTime = time;
            _timelineCanvas.PlayheadTime = time;
            _timelineCanvas.Refresh();
            if (_rulerCanvas != null)
            {
                _rulerCanvas.PlayheadTime = time;
                _rulerCanvas.Refresh();
            }

            UpdatePlayheadLabel(_session != null && _session.CurrentAsset != null ? _session.CurrentAsset.Duration : 0f);
        }

        /// <summary>
        /// 把当前打开的 Act 同步给预览控制器：切换 Act 时先停旧会话、清日志、时间 0、释放旧资源，再按新资产校验；
        /// 同一 Act 且数据/校验变化时通知控制器安全重建（保持当前时间 Seek 或回到初始态）。只在 EditMode 预览域生效。
        /// </summary>
        private void SyncPreviewAsset()
        {
            if (_preview == null)
            {
                return;
            }

            var asset = _session == null ? null : _session.CurrentAsset;
            if (!ReferenceEquals(_preview.Asset, asset) || asset == null || _preview.Asset == null)
            {
                _preview.SetAsset(asset);
            }
            else
            {
                _preview.NotifyAssetEdited(asset);
            }

            // 切换 Act 时预览时间归 0，时间轴播放头与读数同步。
            if (_preview.Time <= 1e-4f && _playheadTime > 1e-4f)
            {
                _playheadTime = 0f;
                if (_timelineCanvas != null)
                {
                    _timelineCanvas.PlayheadTime = 0f;
                    _timelineCanvas.Refresh();
                }

                if (_rulerCanvas != null)
                {
                    _rulerCanvas.PlayheadTime = 0f;
                    _rulerCanvas.Refresh();
                }

                UpdatePlayheadLabel(asset == null ? 0f : asset.Duration);
            }
        }

        // ------------------------------------------------------------------ 工具条：预览控制

        private VisualElement BuildPreviewBar()
        {
            var bar = new VisualElement();
            bar.name = "ActPreviewBar";
            bar.style.flexShrink = 0f;
            bar.style.marginBottom = 6f;
            bar.style.paddingLeft = 10f;
            bar.style.paddingRight = 10f;
            bar.style.paddingTop = 5f;
            bar.style.paddingBottom = 5f;
            bar.style.backgroundColor = PanelColor;
            bar.style.borderTopLeftRadius = 4f;
            bar.style.borderTopRightRadius = 4f;
            bar.style.borderBottomLeftRadius = 4f;
            bar.style.borderBottomRightRadius = 4f;
            AddBorder(bar, SeparatorColor);

            // 预览区顶部：专用 ACT 场景入口 + 紧邻的小设置入口（就地输入/应用）、Build 列表提示。
            bar.Add(BuildPreviewSceneEntry());

            var row = new VisualElement();
            row.name = "ActPreviewBarRow";
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.flexWrap = Wrap.Wrap;
            bar.Add(row);

            var heading = new Label("预览");
            heading.style.fontSize = 11f;
            heading.style.letterSpacing = 1f;
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            heading.style.color = AccentColor;
            heading.style.marginRight = 8f;
            row.Add(heading);

            _previewTargetField = new ObjectField("预览目标")
            {
                name = "ActPreviewTargetField",
                objectType = typeof(GameObject),
                allowSceneObjects = true,
                tooltip = "预览目标：当前活动专用 ACT 场景里的 GameObject（含场景内 Prefab 实例）。可从 Scene/Hierarchy 拖入或用原生对象选择器；预览直接驱动这个真实对象，不克隆、不自动跟随普通 Scene 选择。仅选目标不写入。"
            };
            _previewTargetField.style.marginLeft = 0f;
            _previewTargetField.style.marginRight = 6f;
            _previewTargetField.style.marginTop = 0f;
            _previewTargetField.style.marginBottom = 0f;
            _previewTargetField.style.width = 210f;
            _previewTargetField.labelElement.style.minWidth = 52f;
            _previewTargetField.labelElement.style.fontSize = 10f;
            _previewTargetField.RegisterValueChangedCallback(OnPreviewTargetChanged);
            row.Add(_previewTargetField);

            _previewClearTargetButton = new Button(OnPreviewClearTargetClicked)
            {
                text = "清除目标", name = "ActPreviewClearTargetButton",
                tooltip = "清除预览目标；有进行中的预览轮时先停止并还原目标根再清目标。"
            };
            StylePreviewButton(_previewClearTargetButton);
            row.Add(_previewClearTargetButton);

            AddPreviewSeparator(row);

            _previewPlayButton = new Button(OnPreviewPlayClicked)
            {
                text = "▶ 播放", name = "ActPreviewPlayButton",
                tooltip = "播放/继续：无未结束本轮时先取目标根基线再播放；暂停时从当前时间继续；自然播完后再播放仍是同一轮、同一基线。"
            };
            StylePreviewButton(_previewPlayButton);
            row.Add(_previewPlayButton);

            _previewPauseButton = new Button(OnPreviewPauseClicked)
            {
                text = "⏸ 暂停", name = "ActPreviewPauseButton",
                tooltip = "暂停自动推进；时间停在当前时刻，可拖动播放头擦洗或继续播放。"
            };
            StylePreviewButton(_previewPauseButton);
            row.Add(_previewPauseButton);

            _previewStopButton = new Button(OnPreviewStopClicked)
            {
                text = "⏹ 停止", name = "ActPreviewStopButton",
                tooltip = "停止本轮并还原目标根到轮初基线、时间归 0、清空本轮事件日志；目标选择保留。"
            };
            StylePreviewButton(_previewStopButton);
            row.Add(_previewStopButton);

            _previewLoopToggle = new Toggle("循环") { name = "ActPreviewLoopToggle", value = SessionState.GetBool(PreviewLoopSessionKey, false) };
            _previewLoopToggle.tooltip = "循环播放：到总时长后回到 0 开始下一轮（每轮事件键重新触发、数值/Transform 回到轮初基准）。";
            _previewLoopToggle.style.marginLeft = 4f;
            _previewLoopToggle.style.marginRight = 2f;
            _previewLoopToggle.style.marginTop = 0f;
            _previewLoopToggle.style.marginBottom = 0f;
            _previewLoopToggle.style.fontSize = 10f;
            _previewLoopToggle.RegisterValueChangedCallback(OnPreviewLoopChanged);
            row.Add(_previewLoopToggle);

            var speedCaption = new Label("速度");
            speedCaption.style.fontSize = 10f;
            speedCaption.style.color = MutedColor;
            speedCaption.style.marginLeft = 4f;
            speedCaption.style.marginRight = 2f;
            row.Add(speedCaption);

            _previewSpeedField = new FloatField { name = "ActPreviewSpeedField", value = SessionState.GetFloat(PreviewSpeedSessionKey, 1f), isDelayed = true };
            _previewSpeedField.tooltip = "播放速度倍率（0.1–8）：只缩放时间步长，不改变节点区间与动画/特效的时长拉伸率。回车提交。";
            _previewSpeedField.style.width = 52f;
            _previewSpeedField.style.marginLeft = 0f;
            _previewSpeedField.style.marginRight = 6f;
            _previewSpeedField.style.marginTop = 0f;
            _previewSpeedField.style.marginBottom = 0f;
            _previewSpeedField.style.fontSize = 10f;
            _previewSpeedField.RegisterValueChangedCallback(OnPreviewSpeedChanged);
            row.Add(_previewSpeedField);

            _previewTimeLabel = new Label("0.00 / 0.00 s");
            _previewTimeLabel.name = "ActPreviewTimeLabel";
            _previewTimeLabel.style.fontSize = 11f;
            _previewTimeLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            _previewTimeLabel.style.color = TitleColor;
            _previewTimeLabel.style.marginLeft = 2f;
            _previewTimeLabel.style.marginRight = 8f;
            row.Add(_previewTimeLabel);

            _previewPlayModeButton = new Button(OnPreviewPlayModeClicked)
            {
                text = "Play 模式预览", name = "ActPreviewPlayModeButton",
                tooltip = "Play 模式预览：先结束并还原当前 EditMode 预览轮，再走 Unity 标准保存提示（保存/不保存/取消），并请求 Unity 进入 Play；进入后仍需点「播放」才在真实对象上运行当前 Act。不克隆目标、不新建临时场景或相机。"
            };
            StylePreviewButton(_previewPlayModeButton);
            _previewPlayModeButton.style.color = new Color(0.7f, 0.92f, 1f, 1f);
            _previewPlayModeButton.style.borderTopColor = new Color(0.35f, 0.6f, 0.8f, 0.9f);
            _previewPlayModeButton.style.borderBottomColor = new Color(0.35f, 0.6f, 0.8f, 0.9f);
            _previewPlayModeButton.style.borderLeftColor = new Color(0.35f, 0.6f, 0.8f, 0.9f);
            _previewPlayModeButton.style.borderRightColor = new Color(0.35f, 0.6f, 0.8f, 0.9f);
            row.Add(_previewPlayModeButton);

            _previewStatusLabel = new Label();
            _previewStatusLabel.name = "ActPreviewStatusLabel";
            _previewStatusLabel.style.fontSize = 10f;
            _previewStatusLabel.style.color = MutedColor;
            _previewStatusLabel.style.whiteSpace = WhiteSpace.Normal;
            _previewStatusLabel.style.marginTop = 3f;
            _previewStatusLabel.style.minHeight = 13f;
            bar.Add(_previewStatusLabel);

            return bar;
        }

        // ------------------------------------------------------------------ 专用 ACT 场景入口与路径设置（06）

        /// <summary>
        /// 预览区顶部的专用 ACT 场景入口：「进入 ACT 预览场景」按钮 + 紧邻的小设置入口；
        /// 设置入口展开就地输入/应用区（未展开时 display:none 不占高度），错误原因显示为就地红字；
        /// 专用场景被加入启用 Build 列表时显示可见提示（只读，不修改构建设置）。
        /// </summary>
        private VisualElement BuildPreviewSceneEntry()
        {
            _previewSceneSettingsExpanded = false;
            var container = new VisualElement();
            container.name = "ActPreviewSceneEntry";
            container.style.flexShrink = 0f;

            var entryRow = new VisualElement();
            entryRow.name = "ActPreviewSceneEntryRow";
            entryRow.style.flexDirection = FlexDirection.Row;
            entryRow.style.alignItems = Align.Center;
            entryRow.style.marginBottom = 4f;
            container.Add(entryRow);

            _enterPreviewSceneButton = new Button(OnEnterActPreviewSceneClicked)
            {
                text = "进入 ACT 预览场景",
                name = "ActEnterPreviewSceneButton",
                tooltip = "进入本项目的专用 ACT 预览场景：已加载则只设为活动场景；未加载则按 Unity 标准保存流程（保存/不保存/取消）用 Single 打开；" +
                          "尚无场景资产时才按配置路径创建空舞台（MainCamera + 方向光），并保存刷新导入。不会自动返回原工作场景。"
            };
            StylePreviewButton(_enterPreviewSceneButton);
            entryRow.Add(_enterPreviewSceneButton);

            _previewSceneSettingsButton = new Button(OnPreviewSceneSettingsToggleClicked)
            {
                text = "⚙ 设置",
                name = "ActPreviewSceneSettingsButton",
                tooltip = "修改专用 ACT 场景路径：就地输入并应用，立即保存到项目设置；不创建、移动或切换场景。"
            };
            StylePreviewButton(_previewSceneSettingsButton);
            _previewSceneSettingsButton.style.marginRight = 8f;
            entryRow.Add(_previewSceneSettingsButton);

            _previewSceneStateLabel = new Label();
            _previewSceneStateLabel.name = "ActDedicatedSceneStateLabel";
            _previewSceneStateLabel.style.fontSize = 10f;
            _previewSceneStateLabel.style.color = MutedColor;
            _previewSceneStateLabel.style.marginRight = 8f;
            entryRow.Add(_previewSceneStateLabel);

            var spacer = new VisualElement();
            spacer.style.flexGrow = 1f;
            entryRow.Add(spacer);

            _previewScenePathLabel = new Label();
            _previewScenePathLabel.name = "ActPreviewScenePathLabel";
            _previewScenePathLabel.style.fontSize = 9.5f;
            _previewScenePathLabel.style.color = MutedColor;
            _previewScenePathLabel.style.unityTextAlign = TextAnchor.MiddleRight;
            _previewScenePathLabel.style.overflow = Overflow.Hidden;
            _previewScenePathLabel.style.textOverflow = TextOverflow.Ellipsis;
            _previewScenePathLabel.style.maxWidth = 360f;
            entryRow.Add(_previewScenePathLabel);

            _previewSceneSettingsRow = new VisualElement();
            _previewSceneSettingsRow.name = "ActPreviewSceneSettingsRow";
            _previewSceneSettingsRow.style.flexDirection = FlexDirection.Row;
            _previewSceneSettingsRow.style.alignItems = Align.Center;
            _previewSceneSettingsRow.style.marginBottom = 2f;
            _previewSceneSettingsRow.style.display = DisplayStyle.None;
            container.Add(_previewSceneSettingsRow);

            var pathCaption = new Label("专用场景路径");
            pathCaption.style.fontSize = 10f;
            pathCaption.style.color = MutedColor;
            pathCaption.style.marginRight = 6f;
            pathCaption.style.flexShrink = 0f;
            _previewSceneSettingsRow.Add(pathCaption);

            _previewScenePathField = new TextField();
            _previewScenePathField.name = "ActPreviewScenePathField";
            _previewScenePathField.tooltip = "专用 ACT 场景路径：Assets/ 下的 .unity 工程相对路径（如 Assets/Res/Act/ActPreview.unity）；立即保存，不改动已有场景。";
            _previewScenePathField.style.flexGrow = 1f;
            _previewScenePathField.style.marginLeft = 0f;
            _previewScenePathField.style.marginRight = 4f;
            _previewScenePathField.style.marginTop = 0f;
            _previewScenePathField.style.marginBottom = 0f;
            _previewScenePathField.RegisterCallback<KeyDownEvent>(OnPreviewScenePathFieldKeyDown);
            _previewSceneSettingsRow.Add(_previewScenePathField);

            _applyPreviewScenePathButton = new Button(ApplyPreviewScenePath)
            {
                text = "应用",
                name = "ActApplyPreviewScenePathButton",
                tooltip = "校验并立即保存专用场景路径；非法输入显示红字原因且生效路径不变。改有效路径会先停止并还原旧预览、清空旧目标。"
            };
            StylePreviewButton(_applyPreviewScenePathButton);
            _previewSceneSettingsRow.Add(_applyPreviewScenePathButton);

            var closeButton = new Button(OnPreviewSceneSettingsCloseClicked)
            {
                text = "收起",
                name = "ActPreviewSceneSettingsCloseButton",
                tooltip = "收起专用场景路径设置区"
            };
            StylePreviewButton(closeButton);
            closeButton.style.marginRight = 0f;
            _previewSceneSettingsRow.Add(closeButton);

            _previewScenePathError = new Label();
            _previewScenePathError.name = "ActPreviewScenePathError";
            _previewScenePathError.style.fontSize = 10f;
            _previewScenePathError.style.color = DangerColor;
            _previewScenePathError.style.whiteSpace = WhiteSpace.Normal;
            _previewScenePathError.style.marginBottom = 3f;
            _previewScenePathError.style.display = DisplayStyle.None;
            container.Add(_previewScenePathError);

            _previewSceneBuildWarning = new Label();
            _previewSceneBuildWarning.name = "ActPreviewSceneBuildWarning";
            _previewSceneBuildWarning.style.fontSize = 10f;
            _previewSceneBuildWarning.style.color = WarningColor;
            _previewSceneBuildWarning.style.whiteSpace = WhiteSpace.Normal;
            _previewSceneBuildWarning.style.marginBottom = 3f;
            _previewSceneBuildWarning.style.display = DisplayStyle.None;
            container.Add(_previewSceneBuildWarning);

            return container;
        }

        private void OnPreviewSceneSettingsToggleClicked()
        {
            SetPreviewSceneSettingsExpanded(!_previewSceneSettingsExpanded);
        }

        private void OnPreviewSceneSettingsCloseClicked()
        {
            SetPreviewSceneSettingsExpanded(false);
        }

        private void SetPreviewSceneSettingsExpanded(bool expanded)
        {
            _previewSceneSettingsExpanded = expanded;
            if (_previewSceneSettingsRow != null)
            {
                _previewSceneSettingsRow.style.display = expanded ? DisplayStyle.Flex : DisplayStyle.None;
            }

            ClearPreviewScenePathError();
            if (_previewSceneSettingsButton != null)
            {
                _previewSceneSettingsButton.text = expanded ? "▾ 设置" : "⚙ 设置";
            }

            if (expanded && _previewScenePathField != null)
            {
                _previewScenePathField.SetValueWithoutNotify(ActEditorSettings.Load().ActPreviewSceneAssetPath);
                _previewScenePathField.Focus();
            }
        }

        private void OnPreviewScenePathFieldKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
            {
                ApplyPreviewScenePath();
                evt.StopPropagation();
            }
        }

        private void ShowPreviewScenePathError(string error)
        {
            if (_previewScenePathError == null)
            {
                return;
            }

            _previewScenePathError.text = error ?? string.Empty;
            _previewScenePathError.style.display = string.IsNullOrEmpty(error) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void ClearPreviewScenePathError()
        {
            ShowPreviewScenePathError(null);
        }

        /// <summary>
        /// 应用专用场景路径设置：先做只读校验（非法 → 就地红字、生效值与磁盘不变、不打断当前预览）；
        /// 有效且路径确实变化时，先结束并还原正在跑的预览、清旧目标（旧目标不带到新场景），再立即持久化新路径。
        /// 不创建/移动/复制/删除场景，不切换活动场景。
        /// </summary>
        private void ApplyPreviewScenePath()
        {
            if (_session == null)
            {
                return;
            }

            var input = _previewScenePathField != null ? _previewScenePathField.value : null;
            if (!ActEditorSettings.TryValidateActPreviewScenePath(input, out var normalized, out var error))
            {
                ShowPreviewScenePathError(error);
                ShowFeedback("专用 ACT 场景路径未修改，仍使用：" + ActEditorSettings.Load().ActPreviewSceneAssetPath, true);
                return;
            }

            var before = ActEditorSettings.Load().ActPreviewSceneAssetPath;
            var changed = !string.Equals(before, normalized, StringComparison.Ordinal);
            if (changed && !EndPreviewForScenePathChange(out var stopError))
            {
                ShowPreviewScenePathError(stopError);
                ShowFeedback(stopError, true);
                return;
            }

            if (!ActEditorSettings.Load().TrySetActPreviewScenePath(normalized, out error))
            {
                ShowPreviewScenePathError(error);
                ShowFeedback("专用 ACT 场景路径未修改，仍使用：" + ActEditorSettings.Load().ActPreviewSceneAssetPath, true);
                _preview?.SyncDedicatedSceneState();
                return;
            }

            ClearPreviewScenePathError();
            if (_previewScenePathField != null)
            {
                _previewScenePathField.SetValueWithoutNotify(normalized);
            }

            // 新路径已生效：旧路径下已加载场景不再被认作专用场景，让控制器按真实活动场景同步（旧场景失活即清目标）。
            _preview?.SyncDedicatedSceneState();

            ShowFeedback(changed
                ? "专用 ACT 场景路径已更新并保存：" + normalized + "（只切引用，未创建/移动/切换场景）"
                : "专用 ACT 场景路径未变化：" + normalized, false);
            RefreshDedicatedSceneBar();
            RefreshPreviewControls();
            RefreshPreviewLog();
        }

        /// <summary>
        /// 改有效专用场景路径前的收口：经轮次模型停止并还原当前轮（若在跑）、清空目标、时间归 0、清日志；
        /// 旧路径下已加载场景由 <see cref="ActPreviewSceneService"/> 按新设置判定为非专用场景；旧目标不带入新场景。
        /// Play 域暂不在此阶段改路径（真实 Play 入口由 10 接入）。
        /// </summary>
        private bool EndPreviewForScenePathChange(out string error)
        {
            error = null;
            if (_preview == null)
            {
                return true;
            }

            if (Application.isPlaying)
            {
                error = "Play 模式中不能修改专用 ACT 场景路径，请先退出 Play 模式。";
                return false;
            }

            // 必须在设置资产真正写入新路径之前走模型的 ChangeScenePath：此时旧路径仍被认作专用场景、旧场景仍加载可写，
            // 结束并还原旧轮、清理临时设施、归零、清空旧目标并标记场景失活；保留当前 Act。旧场景留在原地不关闭/不移除。
            _preview.SyncDedicatedSceneState();
            _preview.ChangeScenePath();
            ResetPreviewAfterSceneTransition();
            return true;
        }

        /// <summary>
        /// 进入专用场景（创建/打开/激活）成功后：按真实活动场景同步控制器（旧路径场景失活会结束并还原旧轮、清目标），
        /// 并同步时间轴播放头/目标字段，不把旧场景预览带进专用场景。
        /// </summary>
        private void EndPreviewAfterSceneEntry()
        {
            if (_preview == null || Application.isPlaying)
            {
                return;
            }

            _preview.SyncDedicatedSceneState();
            ResetPreviewAfterSceneTransition();
        }

        private void ResetPreviewAfterSceneTransition()
        {
            if (_previewTargetField != null)
            {
                _previewTargetField.SetValueWithoutNotify(_preview != null ? _preview.Target : null);
            }

            _playheadTime = 0f;
            if (_timelineCanvas != null)
            {
                _timelineCanvas.PlayheadTime = 0f;
                _timelineCanvas.Refresh();
            }

            if (_rulerCanvas != null)
            {
                _rulerCanvas.PlayheadTime = 0f;
                _rulerCanvas.Refresh();
            }

            UpdatePlayheadLabel(_session != null && _session.CurrentAsset != null ? _session.CurrentAsset.Duration : 0f);
            RefreshPreviewControls();
            RefreshPreviewLog();
        }

        /// <summary>「进入 ACT 预览场景」按钮：走 <see cref="ActPreviewSceneService.TryEnterDedicatedScene"/> 的标准保存流程/创建/打开/激活。</summary>
        private void OnEnterActPreviewSceneClicked()
        {
            if (_session == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                ShowFeedback("Play 模式中不能切换场景进入专用 ACT 预览场景；请先退出 Play 模式。", true);
                return;
            }

            if (!ActPreviewSceneService.TryEnterDedicatedScene(ActEditorSettings.Load(), out var result, out var error))
            {
                ShowFeedback("未进入专用 ACT 场景：" + (error ?? "未知原因"), true);
                RefreshDedicatedSceneBar();
                RefreshPreviewControls();
                return;
            }

            EndPreviewAfterSceneEntry();

            string message;
            if (result.Kind == ActPreviewSceneEntryKind.Created)
            {
                message = "已创建并进入专用 ACT 预览场景：" + result.ScenePath;
            }
            else if (result.Kind == ActPreviewSceneEntryKind.Opened)
            {
                message = "已打开并进入专用 ACT 预览场景：" + result.ScenePath;
            }
            else
            {
                message = "已激活专用 ACT 预览场景：" + result.ScenePath;
            }

            ShowFeedback(message, false);
            ShowTimelineFeedback(message, false);
            RefreshDedicatedSceneBar();
            RefreshPreviewControls();
            RefreshPreviewLog();
        }

        // ------------------------------------------------------------------ 专用场景状态/Build 提示刷新

        private void RefreshDedicatedSceneBar()
        {
            var settings = ActEditorSettings.Load();
            var path = settings.ActPreviewSceneAssetPath;
            if (_previewScenePathLabel != null)
            {
                _previewScenePathLabel.text = path;
                _previewScenePathLabel.tooltip = "生效的专用 ACT 场景路径（项目级 ActEditorSettings，立即可持久化）";
            }

            if (_previewSceneStateLabel != null)
            {
                if (ActPreviewSceneService.IsDedicatedSceneActive)
                {
                    _previewSceneStateLabel.text = "● 专用场景已加载并激活";
                    _previewSceneStateLabel.style.color = SuccessColor;
                }
                else if (ActPreviewSceneService.IsDedicatedSceneLoaded)
                {
                    _previewSceneStateLabel.text = "● 专用场景已加载（非活动）：点「进入 ACT 预览场景」激活";
                    _previewSceneStateLabel.style.color = WarningColor;
                }
                else
                {
                    _previewSceneStateLabel.text = "● 未进入专用场景：点「进入 ACT 预览场景」打开或按需创建";
                    _previewSceneStateLabel.style.color = MutedColor;
                }

                _previewSceneStateLabel.tooltip = _previewSceneStateLabel.text;
            }

            var warning = ActPreviewSceneService.GetDedicatedSceneBuildListWarning();
            if (_previewSceneBuildWarning != null)
            {
                _previewSceneBuildWarning.text = warning ?? string.Empty;
                _previewSceneBuildWarning.style.display = string.IsNullOrEmpty(warning) ? DisplayStyle.None : DisplayStyle.Flex;
                _previewSceneBuildWarning.tooltip = warning;
            }

            // 设置区收起时让输入框始终显示生效路径；展开时保留用户草稿，不覆盖正在输入的内容。
            if (!_previewSceneSettingsExpanded && _previewScenePathField != null)
            {
                _previewScenePathField.SetValueWithoutNotify(path);
            }
        }

        /// <summary>编辑器时钟兜底刷新（事件之外每 0.25s 对齐一次 Build 列表/活动场景变化；只读，不创建或切换场景）。</summary>
        private void RefreshDedicatedSceneBarIfDue()
        {
            var now = EditorApplication.timeSinceStartup;
            if (now < _nextDedicatedSceneBarRefresh)
            {
                return;
            }

            _nextDedicatedSceneBarRefresh = now + DedicatedSceneBarRefreshInterval;
            RefreshDedicatedSceneBar();
        }

        private void RegisterDedicatedSceneEvents()
        {
            if (_dedicatedSceneEventsHooked)
            {
                return;
            }

            _dedicatedSceneEventsHooked = true;
            EditorBuildSettings.sceneListChanged += OnDedicatedSceneBuildListChanged;
            EditorSceneManager.activeSceneChangedInEditMode += OnDedicatedSceneActiveChanged;
            EditorSceneManager.sceneOpened += OnDedicatedSceneOpened;
            EditorSceneManager.sceneClosing += OnDedicatedSceneClosing;
            EditorSceneManager.sceneClosed += OnDedicatedSceneClosed;
            EditorSceneManager.sceneUnloaded += OnDedicatedSceneUnloaded;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
            EditorApplication.quitting += OnEditorApplicationQuitting;
        }

        private void UnregisterDedicatedSceneEvents()
        {
            if (!_dedicatedSceneEventsHooked)
            {
                return;
            }

            _dedicatedSceneEventsHooked = false;
            EditorBuildSettings.sceneListChanged -= OnDedicatedSceneBuildListChanged;
            EditorSceneManager.activeSceneChangedInEditMode -= OnDedicatedSceneActiveChanged;
            EditorSceneManager.sceneOpened -= OnDedicatedSceneOpened;
            EditorSceneManager.sceneClosing -= OnDedicatedSceneClosing;
            EditorSceneManager.sceneClosed -= OnDedicatedSceneClosed;
            EditorSceneManager.sceneUnloaded -= OnDedicatedSceneUnloaded;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
            EditorApplication.quitting -= OnEditorApplicationQuitting;
        }

        private void OnDedicatedSceneBuildListChanged()
        {
            if (_previewSceneBuildWarning != null)
            {
                RefreshDedicatedSceneBar();
            }
        }

        private void OnDedicatedSceneActiveChanged(Scene current, Scene next)
        {
            SyncPreviewDedicatedSceneState();
        }

        private void OnDedicatedSceneOpened(Scene scene, OpenSceneMode mode)
        {
            SyncPreviewDedicatedSceneState();
        }

        /// <summary>
        /// 场景关闭前（场景仍加载、对象仍可写）：若正要关闭/卸载的是当前专用 ACT 场景，先按轮次模型 CloseDedicatedScene
        /// 结束并还原旧轮、清理临时设施、时间归 0、清空目标、保留当前 Act，再让 Unity 继续卸载。实测 Single 切走时
        /// activeSceneChangedInEditMode 晚于 sceneClosed（目标已销毁），因此还原必须在这里做；sceneClosed/sceneUnloaded
        /// 之后只做幂等 Sync 对齐。
        /// </summary>
        private void OnDedicatedSceneClosing(Scene scene, bool removingScene)
        {
            if (_preview == null || _preview.IsDisposed)
            {
                return;
            }

            if (!ActPreviewSceneService.IsDedicatedScenePath(scene.path))
            {
                return;
            }

            if (_preview.CloseDedicatedScene())
            {
                RefreshPreviewAfterCloseout();
            }
        }

        private void OnDedicatedSceneClosed(Scene scene)
        {
            if (_preview != null && !_preview.IsDisposed && ActPreviewSceneService.IsDedicatedScenePath(scene.path))
            {
                _preview.CloseDedicatedScene();
            }

            SyncPreviewDedicatedSceneState();
        }

        private void OnDedicatedSceneUnloaded(Scene scene)
        {
            if (_preview != null && !_preview.IsDisposed && ActPreviewSceneService.IsDedicatedScenePath(scene.path))
            {
                _preview.CloseDedicatedScene();
            }

            SyncPreviewDedicatedSceneState();
        }

        private void OnBeforeAssemblyReload()
        {
            HandleScriptsWillReload();
        }

        private void OnEditorApplicationQuitting()
        {
            HandleScriptsWillReload();
        }

        /// <summary>
        /// 正常脚本重载 / 编辑器退出时的同步收口接缝：只做结束并还原、清理临时设施、时间归 0、清空目标、保留当前 Act，
        /// 不做保存、资产刷新或弹窗（<c>AssemblyReloadEvents.beforeAssemblyReload</c> 与 <c>EditorApplication.quitting</c> 都走这里，
        /// 与关窗共用控制器的 <see cref="ActPreviewController.ReloadScripts"/> 收口）。测试可直接调用本内部接缝。
        /// </summary>
        internal void HandleScriptsWillReload()
        {
            if (_preview == null || _preview.IsDisposed)
            {
                return;
            }

            if (_preview.ReloadScripts())
            {
                RefreshPreviewAfterCloseout();
            }
        }

        /// <summary>直接由控制器结束类入口（CloseDedicatedScene / ReloadScripts）收口后的 UI 同步：不改控制器状态，只刷新读数。</summary>
        private void RefreshPreviewAfterCloseout()
        {
            SyncPlayheadFromPreview();
            RefreshPreviewControls();
            RefreshPreviewLog();
            if (_previewSceneStateLabel != null)
            {
                RefreshDedicatedSceneBar();
            }
        }

        /// <summary>
        /// 场景活动状态/Build 列表变化后：让控制器对齐真实活动场景（进入/切走/关闭专用场景→模型命令），
        /// 再刷新控件、日志与播放头读数。只读查询，不创建/切换场景。
        /// </summary>
        private void SyncPreviewDedicatedSceneState()
        {
            if (_preview != null && _preview.SyncDedicatedSceneState())
            {
                RefreshPreviewAfterCloseout();
            }

            if (_previewSceneStateLabel != null)
            {
                RefreshDedicatedSceneBar();
            }
        }

        private static void StylePreviewButton(Button button)
        {
            button.style.fontSize = 10.5f;
            button.style.marginLeft = 0f;
            button.style.marginRight = 3f;
            button.style.marginTop = 0f;
            button.style.marginBottom = 0f;
            button.style.paddingLeft = 7f;
            button.style.paddingRight = 7f;
            button.style.paddingTop = 3f;
            button.style.paddingBottom = 3f;
            button.style.borderTopWidth = 1f;
            button.style.borderBottomWidth = 1f;
            button.style.borderLeftWidth = 1f;
            button.style.borderRightWidth = 1f;
            button.style.borderTopColor = new Color(0.32f, 0.36f, 0.42f, 0.8f);
            button.style.borderBottomColor = new Color(0.32f, 0.36f, 0.42f, 0.8f);
            button.style.borderLeftColor = new Color(0.32f, 0.36f, 0.42f, 0.8f);
            button.style.borderRightColor = new Color(0.32f, 0.36f, 0.42f, 0.8f);
            button.style.borderTopLeftRadius = 3f;
            button.style.borderTopRightRadius = 3f;
            button.style.borderBottomLeftRadius = 3f;
            button.style.borderBottomRightRadius = 3f;
        }

        private static void AddPreviewSeparator(VisualElement row)
        {
            var separator = new VisualElement();
            separator.style.width = 1f;
            separator.style.height = 18f;
            separator.style.backgroundColor = SeparatorColor;
            separator.style.marginLeft = 4f;
            separator.style.marginRight = 6f;
            row.Add(separator);
        }

        // ------------------------------------------------------------------ 中间列底部：可折叠事件日志

        /// <summary>
        /// 时间轴下方的事件日志面板：标题行始终可见（折叠开关、当前条数、清空），内容区默认折叠。
        /// 折叠只隐藏内容，不停止采集；展开时在中间列内部让出有限高度并自行滚动。
        /// </summary>
        private VisualElement BuildPreviewLogPanel()
        {
            _previewLogExpanded = false;
            _syncedPreviewLogVersion = -1;

            var panel = new VisualElement();
            panel.name = "ActPreviewLogPanel";
            panel.style.flexShrink = 0f;
            panel.style.flexDirection = FlexDirection.Column;
            panel.style.marginLeft = 8f;
            panel.style.marginRight = 8f;
            panel.style.marginBottom = 8f;
            panel.style.paddingLeft = 10f;
            panel.style.paddingRight = 10f;
            panel.style.paddingTop = 6f;
            panel.style.paddingBottom = 6f;
            panel.style.backgroundColor = PanelColor;
            panel.style.borderTopLeftRadius = 4f;
            panel.style.borderTopRightRadius = 4f;
            panel.style.borderBottomLeftRadius = 4f;
            panel.style.borderBottomRightRadius = 4f;
            AddBorder(panel, SeparatorColor);
            _previewLogPanel = panel;

            var logHeader = new VisualElement();
            logHeader.name = "ActPreviewLogHeader";
            logHeader.style.flexDirection = FlexDirection.Row;
            logHeader.style.alignItems = Align.Center;
            logHeader.style.flexShrink = 0f;
            logHeader.style.minHeight = 20f;

            _previewLogToggleButton = new Button(OnPreviewLogToggleClicked)
            {
                name = "ActPreviewLogToggleButton",
                tooltip = "展开/收起预览事件日志（折叠时仍持续记录事件并更新条数）"
            };
            StylePreviewButton(_previewLogToggleButton);
            _previewLogToggleButton.style.marginLeft = 0f;
            _previewLogToggleButton.style.marginRight = 6f;
            _previewLogToggleButton.style.paddingLeft = 4f;
            _previewLogToggleButton.style.paddingRight = 6f;
            _previewLogToggleButton.text = LogToggleText(false);
            logHeader.Add(_previewLogToggleButton);

            _previewLogCountLabel = new Label("0 条");
            _previewLogCountLabel.name = "ActPreviewLogCountLabel";
            _previewLogCountLabel.style.fontSize = 9.5f;
            _previewLogCountLabel.style.color = MutedColor;
            _previewLogCountLabel.style.marginLeft = 2f;
            logHeader.Add(_previewLogCountLabel);
            var logSpacer = new VisualElement();
            logSpacer.style.flexGrow = 1f;
            logHeader.Add(logSpacer);
            _previewClearLogButton = new Button(OnPreviewClearLogClicked) { text = "清空", name = "ActPreviewClearLogButton", tooltip = "清空可见预览事件日志（不影响 Act 数据）" };
            StylePreviewButton(_previewClearLogButton);
            _previewClearLogButton.style.marginRight = 0f;
            logHeader.Add(_previewClearLogButton);
            panel.Add(logHeader);

            _previewLogScroll = new ScrollView(ScrollViewMode.Vertical);
            _previewLogScroll.name = "ActPreviewLogList";
            _previewLogScroll.style.flexShrink = 0f;
            _previewLogScroll.style.minHeight = 0f;
            _previewLogScroll.style.backgroundColor = ListColor;
            _previewLogScroll.style.borderTopLeftRadius = 3f;
            _previewLogScroll.style.borderTopRightRadius = 3f;
            _previewLogScroll.style.borderBottomLeftRadius = 3f;
            _previewLogScroll.style.borderBottomRightRadius = 3f;
            AddBorder(_previewLogScroll, new Color(0.27f, 0.3f, 0.35f, 0.7f));
            _previewLogScroll.style.paddingLeft = 4f;
            _previewLogScroll.style.paddingRight = 4f;
            _previewLogScroll.style.paddingTop = 3f;
            _previewLogScroll.style.paddingBottom = 3f;
            _previewLogScroll.style.marginTop = 4f;
            _previewLogScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            _previewLogScroll.style.display = DisplayStyle.None;
            panel.Add(_previewLogScroll);

            return panel;
        }

        private static string LogToggleText(bool expanded)
        {
            return (expanded ? "▾ " : "▸ ") + "预览事件日志";
        }

        private void OnPreviewLogToggleClicked()
        {
            _previewLogExpanded = !_previewLogExpanded;
            ApplyPreviewLogLayout();
            RefreshPreviewLog();
        }

        private void OnMiddleColumnGeometryChanged(GeometryChangedEvent evt)
        {
            ApplyPreviewLogLayout();
        }

        /// <summary>
        /// 折叠：只隐藏内容区（标题行保留），时间轴自动收回其余高度；
        /// 展开：内容区按中间列高度取有限比例/上限，在中间列内滚动，避免压坏两侧栏或窗口。
        /// </summary>
        private void ApplyPreviewLogLayout()
        {
            if (_previewLogScroll == null)
            {
                return;
            }

            _previewLogScroll.style.display = _previewLogExpanded ? DisplayStyle.Flex : DisplayStyle.None;
            if (_previewLogToggleButton != null)
            {
                _previewLogToggleButton.text = LogToggleText(_previewLogExpanded);
            }

            if (!_previewLogExpanded)
            {
                _previewLogScroll.style.height = StyleKeyword.Null;
                return;
            }

            var column = _previewLogPanel != null ? _previewLogPanel.parent : null;
            var available = column != null ? column.layout.height : 0f;
            if (!(available > 0f))
            {
                available = 480f;
            }

            var scrollHeight = Mathf.Clamp(available * PreviewLogExpandedRatio, PreviewLogScrollMinHeight, PreviewLogScrollMaxHeight);
            _previewLogScroll.style.height = scrollHeight;
        }

        private void RefreshPreviewLog()
        {
            if (_previewLogScroll == null || _preview == null)
            {
                return;
            }

            _syncedPreviewLogVersion = _preview.LogVersion;
            var events = _preview.Events;
            if (_previewLogCountLabel != null)
            {
                _previewLogCountLabel.text = events.Count + " 条";
            }

            if (_previewLogToggleButton != null)
            {
                _previewLogToggleButton.text = LogToggleText(_previewLogExpanded);
            }

            // 折叠只隐藏内容：不重建隐藏列表，等展开时再按最新事件一次性构建。
            if (!_previewLogExpanded)
            {
                return;
            }

            var content = _previewLogScroll.contentContainer;
            content.Clear();
            if (events.Count == 0)
            {
                var empty = new Label("尚无事件。播放推进或拖动播放头越过事件键时在此记录（预览日志不调用业务订阅者）。");
                empty.name = "ActPreviewLogEmpty";
                empty.style.fontSize = 9.5f;
                empty.style.color = MutedColor;
                empty.style.whiteSpace = WhiteSpace.Normal;
                empty.style.paddingLeft = 4f;
                empty.style.paddingRight = 4f;
                empty.style.paddingTop = 4f;
                empty.style.paddingBottom = 4f;
                content.Add(empty);
                return;
            }

            var start = Mathf.Max(0, events.Count - ActPreviewController.MaxEventLogEntries);
            for (var i = start; i < events.Count; i++)
            {
                var entry = events[i];
                var row = new Label(entry.FormatLine());
                row.name = "ActPreviewLogRow_" + i;
                row.style.fontSize = 9.5f;
                row.style.whiteSpace = WhiteSpace.Normal;
                row.style.paddingLeft = 4f;
                row.style.paddingRight = 4f;
                row.style.paddingTop = 1f;
                row.style.paddingBottom = 1f;
                if (entry.FromScrub)
                {
                    row.style.color = entry.Reverse ? new Color(0.78f, 0.7f, 1f, 1f) : AccentColor;
                }
                else
                {
                    row.style.color = entry.Phase == ActEventPhase.Enter ? SuccessColor : WarningColor;
                }

                row.tooltip = "节点 id：" + entry.NodeId + "；事件键：" + entry.Key;
                content.Add(row);
            }

            _previewLogScroll.scrollOffset = new Vector2(0f, float.MaxValue);
        }

        // ------------------------------------------------------------------ 预览控制事件

        private void OnPreviewTargetChanged(ChangeEvent<UnityEngine.Object> evt)
        {
            if (_preview == null)
            {
                return;
            }

            if (evt.newValue != null && !(evt.newValue is GameObject))
            {
                // 原生 ObjectField（objectType=GameObject）本应过滤非 GameObject；直接派发的事件仍防御性拒绝并回滚显示。
                ShowFeedback("无法选择预览目标：预览目标必须是当前活动专用 ACT 场景里的 GameObject。", true);
                _previewTargetField.SetValueWithoutNotify(_preview.Target);
                RefreshPreviewControls();
                return;
            }

            var go = evt.newValue as GameObject;
            if (_preview.SetTarget(go))
            {
                if (go != null)
                {
                    ShowFeedback("预览目标已选定：" + go.name + "（直接驱动专用场景中的真实对象，不克隆；仅选目标不写入）", false);
                }
                else
                {
                    ShowFeedback("已清除预览目标。", false);
                }

                SyncPlayheadFromPreview();
                UpdatePlayheadLabel(_session != null && _session.CurrentAsset != null ? _session.CurrentAsset.Duration : 0f);
            }
            else
            {
                ShowFeedback("无法选择预览目标：" + (_preview.LastActionMessage ?? "只能选择当前活动专用 ACT 场景里的 GameObject。"), true);
                _previewTargetField.SetValueWithoutNotify(_preview.Target);
            }

            RefreshPreviewControls();
        }

        private void OnPreviewClearTargetClicked()
        {
            if (_preview == null)
            {
                return;
            }

            _preview.ClearTarget();
            _previewTargetField.SetValueWithoutNotify(_preview.Target);
            ShowFeedback("已清除预览目标。", false);
            SyncPlayheadFromPreview();
            UpdatePlayheadLabel(_session != null && _session.CurrentAsset != null ? _session.CurrentAsset.Duration : 0f);
            RefreshPreviewControls();
        }

        private void OnPreviewPlayClicked()
        {
            if (_preview == null)
            {
                return;
            }

            if (_preview.Play())
            {
                ShowTimelineFeedback(_preview.State == ActPreviewState.Preparing
                    ? "预览：正在加载资源（Preparing）…"
                    : "预览开始/继续：直接驱动专用 ACT 场景里的真实目标（不克隆）。", false);
            }
            else
            {
                var reason = _preview.LastActionMessage ?? _preview.GateReason ?? "无法预览。";
                ShowFeedback("无法预览：" + reason, true);
                ShowTimelineFeedback("无法预览：" + reason, true);
            }

            RefreshPreviewControls();
        }

        private void OnPreviewPauseClicked()
        {
            if (_preview == null)
            {
                return;
            }

            _preview.Pause();
            RefreshPreviewControls();
        }

        private void OnPreviewStopClicked()
        {
            if (_preview == null)
            {
                return;
            }

            _preview.Stop();
            _playheadTime = 0f;
            if (_timelineCanvas != null)
            {
                _timelineCanvas.PlayheadTime = 0f;
                _timelineCanvas.Refresh();
            }

            if (_rulerCanvas != null)
            {
                _rulerCanvas.PlayheadTime = 0f;
                _rulerCanvas.Refresh();
            }

            UpdatePlayheadLabel(_session != null && _session.CurrentAsset != null ? _session.CurrentAsset.Duration : 0f);
            RefreshPreviewControls();
        }

        private void OnPreviewLoopChanged(ChangeEvent<bool> evt)
        {
            SessionState.SetBool(PreviewLoopSessionKey, evt.newValue);
            _preview?.SetLoop(evt.newValue);
        }

        private void OnPreviewSpeedChanged(ChangeEvent<float> evt)
        {
            if (_preview == null)
            {
                return;
            }

            _preview.SetSpeed(evt.newValue);
            var applied = _preview.Speed;
            if (_previewSpeedField != null && Mathf.Abs(_previewSpeedField.value - applied) > 1e-4f)
            {
                _previewSpeedField.SetValueWithoutNotify(applied);
            }

            SessionState.SetFloat(PreviewSpeedSessionKey, applied);
        }

        private void OnPreviewPlayModeClicked()
        {
            if (_preview == null)
            {
                return;
            }

            var entry = PlayEntry;

            if (Application.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode || _preview.IsPlayDomain)
            {
                // Play 中（或正在切换）：按钮是「退出 Play 模式预览」→ 只请求退出 Unity Play；收口走 ExitingPlayMode/EnteredEditMode。
                _previewEntryPending = false;
                entry.ExitPlay();
                RefreshPreviewControls();
                return;
            }

            if (_previewEntryPending)
            {
                return;
            }

            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                ShowFeedback("编辑器正在编译/刷新资源：暂不能进入 Play 模式预览，请稍候重试。", true);
                ShowTimelineFeedback("编辑器正在编译/刷新资源：暂不能进入 Play 模式预览。", true);
                RefreshPreviewControls();
                return;
            }

            _previewEntryPending = true;
            try
            {
                ActPreviewPlayIdentity.ClearReturnHandoff();

                // 1) 进入 Play 的边界：先结束并还原仍在进行的 EditMode 轮（含自然播完未停止）；不移动/另建/关闭任何场景。
                _preview.SyncDedicatedSceneState();
                _preview.EnterPlay();

                // 2) 还原后专用场景仍脏 → Unity 标准保存提示（保存 / 不保存 / 取消；由 Unity 问当前所有已修改场景）。
                //    取消 → 不进入 Play、不自动保存；把域切回 EditMode（无轮无基线，不还原/不清理），目标保留、时间 0。
                if (!entry.ConfirmSaveForPlay())
                {
                    _preview.ExitPlay(true);
                    ActPreviewPlayIdentity.ClearEntryHandoff();
                    SyncPlayheadFromPreview();
                    if (_previewTargetField != null)
                    {
                        _previewTargetField.SetValueWithoutNotify(_preview.Target);
                    }

                    ShowFeedback("已取消进入 Play 模式预览：EditMode 预览轮已结束并还原（不进入 Play、未自动保存场景）。", false);
                    ShowTimelineFeedback("已取消进入 Play 模式预览：已结束并还原 EditMode 预览轮。", false);
                    return;
                }

                // 3) 保存决定后抓目标身份（GlobalObjectId）写 SessionState；只存字符串身份与专用场景路径，
                //    不存快照/对象引用/实例 ID/名字/层级路径，不拿同名同路径另一实例冒充。
                ActPreviewPlayIdentity.TryWriteEntryHandoff(_preview.Target);
                ActPreviewPlayIdentity.ClearReturnHandoff();

                // 4) 只请求 Unity 进入 Play：不调用控制器 Play()、不取 Play 基线、不切换/关闭/隔离任何场景、不建临时对象。
                entry.EnterPlay();
                ShowFeedback("已请求 Unity 进入 Play 模式预览：进入后由真实 ActRunner 驱动；点窗口「播放」才开始当前 Act。", false);
                ShowTimelineFeedback("已请求 Unity 进入 Play 模式预览：进入不等于已播放，点「播放」才运行当前 Act。", false);
            }
            finally
            {
                _previewEntryPending = false;
                RefreshPreviewControls();
            }
        }

        private void OnPreviewClearLogClicked()
        {
            _preview?.ClearEventLog();
            RefreshPreviewLog();
        }

        // ------------------------------------------------------------------ 预览 UI 同步

        private void RefreshPreviewGate()
        {
            RefreshPreviewControls();
        }

        private static bool AssetHasPlayModeOnlyNodes(ActAsset asset)
        {
            if (asset == null || asset.tracks == null)
            {
                return false;
            }

            for (var t = 0; t < asset.tracks.Count; t++)
            {
                var track = asset.tracks[t];
                if (track == null || track.nodes == null)
                {
                    continue;
                }

                for (var n = 0; n < track.nodes.Count; n++)
                {
                    if (ActNodeRegistry.IsPlayModeOnly(track.nodes[n]))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void RefreshPreviewControls()
        {
            if (_previewStatusLabel == null || _preview == null)
            {
                return;
            }

            var preview = _preview;
            var sceneActive = preview.IsDedicatedSceneActive;
            var phase = preview.PlaybackPhase;
            var gate = preview.GateReason;
            var target = preview.Target;
            var roundOpen = preview.IsRoundOpen;
            var playDomain = preview.IsPlayDomain;
            var inPlayOrTransition = playDomain || Application.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode;

            if (_previewTimeLabel != null)
            {
                var time = preview.Time;
                var duration = preview.Duration;
                _previewTimeLabel.text = time.ToString("0.00", CultureInfo.InvariantCulture) + " / " +
                                         duration.ToString("0.00", CultureInfo.InvariantCulture) + " s";
                _previewTimeLabel.tooltip = "当前时间 / 总时长（秒）；拖动时间轴刻度尺或点击空白可即时擦洗当前真实目标。";
            }

            if (_previewTargetField != null)
            {
                if (!ReferenceEquals(_previewTargetField.value, target))
                {
                    _previewTargetField.SetValueWithoutNotify(target);
                }

                // 专用场景未加载/非活动时目标字段与全部预览控件禁用；仅「进入」与路径设置始终可达。
                _previewTargetField.SetEnabled(sceneActive);
            }

            _previewClearTargetButton?.SetEnabled(sceneActive && target != null);
            _previewLoopToggle?.SetEnabled(sceneActive);
            _previewSpeedField?.SetEnabled(sceneActive);

            var canPlay = sceneActive && gate == null && phase != ActPreviewPlaybackPhase.Playing;
            _previewPlayButton?.SetEnabled(canPlay);
            _previewPauseButton?.SetEnabled(sceneActive && phase == ActPreviewPlaybackPhase.Playing && preview.State != ActPreviewState.Preparing);
            _previewStopButton?.SetEnabled(sceneActive && roundOpen);

            if (_previewPlayButton != null)
            {
                _previewPlayButton.tooltip = canPlay
                    ? "播放/继续：无未结束本轮时先取目标根基线再播放；暂停时从当前时间继续；自然播完后再次播放仍是同一轮（不重取基线）。"
                    : "无法播放：" + (gate ?? preview.LastActionMessage ?? "请先进入专用 ACT 场景并选择预览目标。");
            }

            if (_previewPlayModeButton != null)
            {
                // ticket 10：按钮在任何状态都可用（不依赖 Act/目标/专用场景）；Play 中（或正在切换）变为退出入口。
                _previewPlayModeButton.text = inPlayOrTransition ? "退出 Play 模式预览" : "Play 模式预览";
                _previewPlayModeButton.SetEnabled(!_previewEntryPending);
                _previewPlayModeButton.tooltip = inPlayOrTransition
                    ? "退出 Unity Play 模式预览：点击请求结束 Unity Play 并统一收口（Unity 自带停止按钮同样收口）。"
                    : "Play 模式预览：先结束并还原当前 EditMode 预览轮，再走 Unity 标准保存提示（保存/不保存/取消），并请求 Unity 进入 Play；进入后仍需点「播放」才在真实对象上运行当前 Act。不克隆目标、不新建临时场景或相机。";
            }

            string status;
            Color statusColor;
            var playOnlyHint = preview.Asset != null && AssetHasPlayModeOnlyNodes(preview.Asset)
                ? (playDomain ? " · 含「需 Play 模式预览」节点：Play 中真实执行" : " · 含「需 Play 模式预览」节点：EditMode 下只校验不执行")
                : string.Empty;
            var hasBlockingProblem = false;
            var previewProblems = preview.Problems;
            for (var i = 0; i < previewProblems.Count; i++)
            {
                if (previewProblems[i].BlocksPlayback)
                {
                    hasBlockingProblem = true;
                    break;
                }
            }

            if (!sceneActive)
            {
                status = preview.Guidance ?? "请先点击「进入 ACT 预览场景」进入专用 ACT 场景。";
                statusColor = WarningColor;
            }
            else if (preview.Asset == null)
            {
                status = preview.Guidance ?? "未打开 Act。";
                statusColor = MutedColor;
            }
            else if (hasBlockingProblem)
            {
                status = preview.Guidance ?? ("✗ 预览已禁用：" + (gate ?? "存在阻塞性校验 Error"));
                statusColor = DangerColor;
            }
            else if (target == null)
            {
                status = preview.Guidance ?? "未选择预览目标。";
                statusColor = WarningColor;
            }
            else if (phase == ActPreviewPlaybackPhase.Failed)
            {
                status = preview.Guidance ?? ("✗ 预览失败：" + (preview.ErrorReason ?? "未知原因"));
                statusColor = DangerColor;
            }
            else if (preview.State == ActPreviewState.Preparing)
            {
                status = "⏳ 正在加载资源（Preparing）… 就绪后才开始计时；可停止或等待。";
                statusColor = WarningColor;
            }
            else if (phase == ActPreviewPlaybackPhase.Playing)
            {
                status = playDomain
                    ? "▶ Play 模式预览中 · Unity 真实 PlayerLoop 驱动场景对象「" + target.name + "」" + playOnlyHint
                    : "▶ 播放中 · 真实编辑器时钟 · 直接驱动场景对象「" + target.name + "」" + playOnlyHint;
                statusColor = SuccessColor;
            }
            else if (phase == ActPreviewPlaybackPhase.Paused)
            {
                status = (playDomain ? "⏸ 已暂停（Play 模式预览） · 时间 " : "⏸ 已暂停 · 时间 ") +
                         preview.Time.ToString("0.00", CultureInfo.InvariantCulture) +
                         " s · 可拖动播放头擦洗或继续播放" + playOnlyHint;
                statusColor = WarningColor;
            }
            else if (phase == ActPreviewPlaybackPhase.Completed)
            {
                status = (playDomain ? "✓ Play 模式预览本轮已自然播完" : "✓ 本轮已自然播完") +
                         "（停在末帧，仍是同一轮/原基线）· 点「停止」还原到轮初基线，或再次播放" + playOnlyHint;
                statusColor = SuccessColor;
            }
            else
            {
                status = playDomain
                    ? "就绪（Play 模式预览）· 点「播放」由真实 ActRunner 驱动专用场景对象「" + target.name + "」；进入 Play 不等于已播放" + playOnlyHint
                    : "就绪 · 直接驱动专用场景对象「" + target.name + "」" + playOnlyHint;
                statusColor = SuccessColor;
            }

            _previewStatusLabel.text = status;
            _previewStatusLabel.style.color = statusColor;
            _previewStatusLabel.tooltip = status;
        }
    }
}
