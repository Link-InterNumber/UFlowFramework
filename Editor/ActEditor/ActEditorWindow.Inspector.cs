using System;
using System.Collections.Generic;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>右侧节点属性面板：公共 start/length 单独控区、自动 PropertyField 字段、自定义绘制器与校验反馈。</summary>
    public sealed partial class ActEditorWindow
    {
        private ScrollView _inspectorScroll;
        private SerializedObject _inspectorSerialized;
        private FloatField _inspectorStartField;
        private FloatField _inspectorLengthField;
        private Label _inspectorTimeErrorLabel;
        private VisualElement _inspectorMessagesContainer;
        private string _inspectorTimeErrorText;
        // 自定义绘制器若实现 IActNodeInspectorRefresh，在公共区时间/字段编辑后会被要求刷新只读派生显示（不重建控件）。
        private IActNodeInspectorRefresh _inspectorDerivedRefresh;

        private VisualElement BuildInspector()
        {
            var panel = new VisualElement();
            panel.name = "ActInspectorPanel";
            panel.style.flexGrow = 1f;
            panel.style.flexShrink = 1f;
            panel.style.minWidth = 0f;
            panel.style.minHeight = 0f;
            panel.style.flexDirection = FlexDirection.Column;
            panel.style.marginBottom = 8f;
            panel.style.paddingLeft = 10f;
            panel.style.paddingRight = 10f;
            panel.style.paddingTop = 8f;
            panel.style.paddingBottom = 8f;
            panel.style.backgroundColor = PanelColor;
            panel.style.borderTopLeftRadius = 4f;
            panel.style.borderTopRightRadius = 4f;
            panel.style.borderBottomLeftRadius = 4f;
            panel.style.borderBottomRightRadius = 4f;
            AddBorder(panel, SeparatorColor);

            var heading = new VisualElement();
            heading.style.flexDirection = FlexDirection.Row;
            heading.style.alignItems = Align.Center;
            heading.style.marginBottom = 6f;
            var headingLabel = new Label("节点属性");
            headingLabel.style.fontSize = 11f;
            headingLabel.style.letterSpacing = 1f;
            headingLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            headingLabel.style.color = MutedColor;
            heading.Add(headingLabel);
            var spacer = new VisualElement();
            spacer.style.flexGrow = 1f;
            heading.Add(spacer);
            var hint = new Label("SerializedProperty");
            hint.style.fontSize = 9f;
            hint.style.color = new Color(0.5f, 0.55f, 0.62f, 1f);
            heading.Add(hint);
            panel.Add(heading);

            _inspectorScroll = new ScrollView(ScrollViewMode.Vertical);
            _inspectorScroll.name = "ActInspectorBody";
            _inspectorScroll.style.flexGrow = 1f;
            _inspectorScroll.style.minHeight = 0f;
            _inspectorScroll.style.backgroundColor = new Color(0.1f, 0.11f, 0.135f, 0.9f);
            _inspectorScroll.style.borderTopLeftRadius = 3f;
            _inspectorScroll.style.borderTopRightRadius = 3f;
            _inspectorScroll.style.borderBottomLeftRadius = 3f;
            _inspectorScroll.style.borderBottomRightRadius = 3f;
            AddBorder(_inspectorScroll, new Color(0.27f, 0.3f, 0.35f, 0.7f));
            _inspectorScroll.style.paddingLeft = 10f;
            _inspectorScroll.style.paddingRight = 10f;
            _inspectorScroll.style.paddingTop = 8f;
            _inspectorScroll.style.paddingBottom = 10f;
            // 所有 PropertyField（默认字段与自定义绘制器）的改动都会冒泡到这里。
            _inspectorScroll.RegisterCallback<SerializedPropertyChangeEvent>(OnInspectorSerializedPropertyChanged);
            panel.Add(_inspectorScroll);

            return panel;
        }

        /// <summary>
        /// 为仅 Play 模式执行的节点构建属性面板顶部的显著徽标（「需 Play 模式预览」+ 仅 Play 模式执行说明）；可执行节点/未知类型
        /// 返回 null。真实窗口的属性面板与测试共用这一构建方法，确保 UI 标记来自 <see cref="ActNodeDescriptor.PlayModeOnly"/>。
        /// Builds the prominent Play-mode-only badge shown at the top of the inspector; null for executable nodes.
        /// </summary>
        public static Label CreatePlayOnlyInspectorBadge(ActNodeDescriptor descriptor)
        {
            if (descriptor == null || !descriptor.PlayModeOnly)
            {
                return null;
            }

            var badge = new Label("▶ " + ActNodeDescriptor.PlayModePreviewText + " · 仅 Play 模式执行；EditMode 下只校验，不执行运行时");
            badge.name = "ActInspectorPlayOnlyBadge";
            badge.tooltip = ActNodeDescriptor.PlayModePreviewText + "：该节点在 EditMode 下只校验并高亮标记，不会实例化/播放；" +
                            "真实执行（音效播放、粒子实例化与时长拉伸）在 Play 模式中验证。";
            badge.style.fontSize = 10f;
            badge.style.color = WarningColor;
            badge.style.whiteSpace = WhiteSpace.Normal;
            badge.style.backgroundColor = new Color(0.28f, 0.21f, 0.1f, 0.7f);
            badge.style.paddingLeft = 6f;
            badge.style.paddingRight = 6f;
            badge.style.paddingTop = 3f;
            badge.style.paddingBottom = 3f;
            badge.style.marginBottom = 6f;
            return badge;
        }

        private void DisposeInspectorSerializedObject()
        {
            if (_inspectorSerialized != null)
            {
                _inspectorSerialized.Dispose();
                _inspectorSerialized = null;
            }

            _inspectorStartField = null;
            _inspectorLengthField = null;
            _inspectorTimeErrorLabel = null;
            _inspectorMessagesContainer = null;
            _inspectorDerivedRefresh = null;
        }

        private bool TryGetSelectedNode(out int trackIndex, out int nodeIndex, out ActNode node)
        {
            trackIndex = _selectedTrack;
            nodeIndex = _selectedNode;
            node = null;
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null || asset.tracks == null || trackIndex < 0 || trackIndex >= asset.tracks.Count)
            {
                return false;
            }

            var track = asset.tracks[trackIndex];
            if (track == null || track.nodes == null || nodeIndex < 0 || nodeIndex >= track.nodes.Count)
            {
                return false;
            }

            node = track.nodes[nodeIndex];
            return node != null;
        }

        private void RefreshInspector()
        {
            if (_inspectorScroll == null)
            {
                return;
            }

            var content = _inspectorScroll.contentContainer;
            content.Clear();
            DisposeInspectorSerializedObject();
            _inspectorTimeErrorLabel = null;

            var asset = _session == null ? null : _session.CurrentAsset;
            var trackIndex = -1;
            var nodeIndex = -1;
            ActNode node = null;
            var hasSelection = asset != null && TryGetSelectedNode(out trackIndex, out nodeIndex, out node);
            if (asset != null && _selection.Count > 1)
            {
                BuildMultiSelectionInspector(content, asset);
                return;
            }

            if (!hasSelection)
            {
                var guide = new Label(asset == null
                    ? "未打开 Act。\n\n在左侧文件列表中点选或新建一个 Act，然后从节点库拖入节点。"
                    : "未选中节点。\n\n在时间轴中单击一个节点块，这里会自动列出它的开始时间、时长与全部公开序列化字段；Ctrl/Cmd 点击可多选，Shift 点击选范围，空白处拖动框选。\n\n所有字段编辑都会写入 Undo，可撤销 / 重做。");
                guide.name = "ActInspectorEmpty";
                guide.style.fontSize = 12f;
                guide.style.color = MutedColor;
                guide.style.whiteSpace = WhiteSpace.Normal;
                guide.style.marginTop = 12f;
                content.Add(guide);
                return;
            }

            var descriptor = ActNodeRegistry.Find(node.GetType());
            var displayName = descriptor == null ? node.GetType().Name : descriptor.DisplayName;
            _inspectorSerialized = new SerializedObject(asset);
            var nodeProperty = ActNodeProperties.Find(_inspectorSerialized, trackIndex, nodeIndex);
            if (nodeProperty == null)
            {
                var missing = new Label("无法读取选中节点的序列化数据，请重新选择节点或执行一次撤销刷新。");
                missing.name = "ActInspectorReadError";
                missing.style.fontSize = 12f;
                missing.style.color = DangerColor;
                missing.style.whiteSpace = WhiteSpace.Normal;
                content.Add(missing);
                return;
            }

            // 标题区：显示名、分类、PlayModeOnly 徽标、类型说明。
            var title = new Label(displayName);
            title.name = "ActInspectorTitle";
            title.style.fontSize = 16f;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.color = TitleColor;
            title.style.whiteSpace = WhiteSpace.Normal;
            content.Add(title);

            var meta = new Label((descriptor == null ? "未注册类型" : descriptor.Category) + " · " + node.GetType().FullName);
            meta.name = "ActInspectorMeta";
            meta.style.fontSize = 10f;
            meta.style.color = descriptor == null ? WarningColor : AccentColor;
            meta.style.whiteSpace = WhiteSpace.Normal;
            meta.style.marginTop = 2f;
            meta.style.marginBottom = 6f;
            content.Add(meta);

            var playOnlyBadge = CreatePlayOnlyInspectorBadge(descriptor);
            if (playOnlyBadge != null)
            {
                content.Add(playOnlyBadge);
            }

            if (descriptor == null)
            {
                var unregistered = new Label("该节点类型未在节点库注册（缺少 [ActNode] 或为旧数据）；仍可编辑其序列化字段。");
                unregistered.name = "ActInspectorUnregisteredHint";
                unregistered.style.fontSize = 10.5f;
                unregistered.style.color = WarningColor;
                unregistered.style.whiteSpace = WhiteSpace.Normal;
                unregistered.style.marginBottom = 6f;
                content.Add(unregistered);
            }

            if (descriptor != null && !string.IsNullOrEmpty(descriptor.Description))
            {
                var description = new Label(descriptor.Description);
                description.name = "ActInspectorDescription";
                description.style.fontSize = 11f;
                description.style.color = MutedColor;
                description.style.whiteSpace = WhiteSpace.Normal;
                description.style.marginBottom = 6f;
                content.Add(description);
            }

            AddInspectorSeparator(content);
            content.Add(MakeInspectorSectionTitle("公共时间（start / length）"));

            var idRow = new VisualElement();
            idRow.style.flexDirection = FlexDirection.Row;
            idRow.style.alignItems = Align.Center;
            idRow.style.marginBottom = 4f;
            var idCaption = new Label("id");
            idCaption.style.fontSize = 10f;
            idCaption.style.color = MutedColor;
            idCaption.style.width = 64f;
            idCaption.style.flexShrink = 0f;
            idRow.Add(idCaption);
            var idField = new TextField
            {
                name = "ActInspectorIdField",
                value = node.id ?? string.Empty,
                isReadOnly = true,
                tooltip = "节点稳定唯一 id（GUID 文本）；只读。复制/粘贴时自动生成新 id。"
            };
            idField.style.flexGrow = 1f;
            idField.style.marginLeft = 0f;
            idField.style.marginRight = 0f;
            idField.style.marginTop = 0f;
            idField.style.marginBottom = 0f;
            idField.style.fontSize = 10f;
            idRow.Add(idField);
            content.Add(idRow);

            var startColumn = BuildInspectorTimeField("开始 (s)", node.start, "ActInspectorStartField",
                "开始时间 start（秒，≥ 0）；不得与同轨道其他节点重叠。回车或失去焦点提交。", out _inspectorStartField);
            var lengthColumn = BuildInspectorTimeField("时长 (s)", node.length, "ActInspectorLengthField",
                "节点时长 length（秒，≥ 0.01）；不得与同轨道其他节点重叠。回车或失去焦点提交。", out _inspectorLengthField);
            var timeRow = new VisualElement();
            timeRow.style.flexDirection = FlexDirection.Row;
            timeRow.style.alignItems = Align.FlexEnd;
            timeRow.style.marginBottom = 2f;
            timeRow.Add(startColumn);
            lengthColumn.style.marginLeft = 8f;
            timeRow.Add(lengthColumn);
            content.Add(timeRow);

            _inspectorTimeErrorLabel = new Label();
            _inspectorTimeErrorLabel.name = "ActInspectorTimeError";
            _inspectorTimeErrorLabel.style.fontSize = 10.5f;
            _inspectorTimeErrorLabel.style.color = DangerColor;
            _inspectorTimeErrorLabel.style.whiteSpace = WhiteSpace.Normal;
            _inspectorTimeErrorLabel.style.marginBottom = 4f;
            content.Add(_inspectorTimeErrorLabel);
            UpdateInspectorTimeErrorLabel();

            _inspectorStartField.RegisterValueChangedCallback(_ => OnInspectorTimeFieldsChanged());
            _inspectorLengthField.RegisterValueChangedCallback(_ => OnInspectorTimeFieldsChanged());

            var timeHint = new Label("约束：start ≥ 0、length ≥ 0.01、同轨道不得重叠。与拖动同样校验，非法输入不会写入资产，也不会产生 Undo。");
            timeHint.style.fontSize = 9.5f;
            timeHint.style.color = MutedColor;
            timeHint.style.whiteSpace = WhiteSpace.Normal;
            timeHint.style.marginBottom = 6f;
            content.Add(timeHint);

            AddInspectorSeparator(content);
            content.Add(MakeInspectorSectionTitle("节点字段"));

            ActNodeInspectorRegistry.TryResolve(node.GetType(), out var customInspector, out var customError);
            if (customError != null)
            {
                var fallbackNote = new Label("自定义绘制器不可用，已回退到自动字段：" + customError);
                fallbackNote.name = "ActInspectorCustomFallback";
                fallbackNote.style.fontSize = 10f;
                fallbackNote.style.color = WarningColor;
                fallbackNote.style.whiteSpace = WhiteSpace.Normal;
                fallbackNote.style.marginBottom = 4f;
                content.Add(fallbackNote);
                AddAutoFields(content, nodeProperty);
            }
            else if (customInspector != null)
            {
                VisualElement customElement = null;
                try
                {
                    customElement = customInspector.CreateInspector(
                        new ActNodeInspectorContext(_inspectorSerialized, nodeProperty, node, descriptor));
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[ActEditor] 节点 " + node.GetType().FullName + " 的自定义属性绘制器抛出异常：" +
                                     exception.Message + "。已回退到自动字段。");
                    customElement = null;
                }

                if (customElement != null)
                {
                    var wrapper = new VisualElement();
                    wrapper.name = "ActInspectorCustom";
                    wrapper.Add(customElement);
                    content.Add(wrapper);
                    _inspectorDerivedRefresh = customElement as IActNodeInspectorRefresh;

                    var customHint = new Label("自定义绘制器：" + customInspector.GetType().Name + "（使用 PropertyField 写入，Undo 生效）。");
                    customHint.style.fontSize = 9.5f;
                    customHint.style.color = MutedColor;
                    customHint.style.whiteSpace = WhiteSpace.Normal;
                    customHint.style.marginTop = 4f;
                    content.Add(customHint);
                }
                else
                {
                    var fallbackNote = new Label("自定义绘制器不可用，已回退到自动字段：绘制器返回了空内容或抛出异常。");
                    fallbackNote.name = "ActInspectorCustomFallback";
                    fallbackNote.style.fontSize = 10f;
                    fallbackNote.style.color = WarningColor;
                    fallbackNote.style.whiteSpace = WhiteSpace.Normal;
                    fallbackNote.style.marginBottom = 4f;
                    content.Add(fallbackNote);
                    AddAutoFields(content, nodeProperty);
                }
            }
            else
            {
                AddAutoFields(content, nodeProperty);
            }

            AddInspectorSeparator(content);
            _inspectorMessagesContainer = new VisualElement();
            _inspectorMessagesContainer.name = "ActInspectorMessages";
            content.Add(_inspectorMessagesContainer);
            RefreshInspectorMessages();
        }

        private VisualElement BuildInspectorTimeField(string caption, float value, string name, string tooltip,
            out FloatField field)
        {
            var column = new VisualElement();
            column.style.flexGrow = 1f;
            column.style.flexBasis = 0f;
            column.style.minWidth = 0f;

            var captionLabel = new Label(caption);
            captionLabel.style.fontSize = 10f;
            captionLabel.style.color = MutedColor;
            captionLabel.style.marginBottom = 2f;
            captionLabel.style.marginLeft = 2f;
            column.Add(captionLabel);

            field = new FloatField
            {
                name = name,
                value = value,
                isDelayed = true,
                tooltip = tooltip
            };
            field.label = string.Empty;
            field.style.marginLeft = 0f;
            field.style.marginRight = 0f;
            field.style.marginTop = 0f;
            field.style.marginBottom = 0f;
            field.style.fontSize = 11f;
            column.Add(field);
            return column;
        }

        private void AddAutoFields(VisualElement content, SerializedProperty nodeProperty)
        {
            var fieldsContainer = new VisualElement();
            fieldsContainer.name = "ActInspectorFields";
            content.Add(fieldsContainer);

            var count = 0;
            foreach (var property in ActNodeProperties.Fields(nodeProperty))
            {
                var propertyField = new PropertyField(property.Copy(), property.displayName);
                propertyField.name = "ActField_" + property.name;
                propertyField.style.marginLeft = 0f;
                propertyField.style.marginRight = 0f;
                propertyField.style.marginTop = 2f;
                propertyField.style.marginBottom = 4f;
                BindingExtensions.BindProperty(propertyField, property);
                fieldsContainer.Add(propertyField);
                count++;
            }

            if (count == 0)
            {
                var empty = new Label("该节点除 start / length / id 外没有公开的序列化字段。");
                empty.name = "ActInspectorNoFields";
                empty.style.fontSize = 11f;
                empty.style.color = MutedColor;
                empty.style.whiteSpace = WhiteSpace.Normal;
                fieldsContainer.Add(empty);
            }
            else
            {
                var hint = new Label("自动字段来自节点的公开序列化字段；标准 PropertyDrawer（如 Range、Vector3、对象选择等）直接生效，编辑即时写入 Undo。");
                hint.style.fontSize = 9.5f;
                hint.style.color = MutedColor;
                hint.style.whiteSpace = WhiteSpace.Normal;
                hint.style.marginTop = 4f;
                fieldsContainer.Add(hint);
            }
        }

        private static void AddInspectorSeparator(VisualElement content)
        {
            var separator = new VisualElement();
            separator.style.height = 1f;
            separator.style.backgroundColor = SeparatorColor;
            separator.style.marginTop = 6f;
            separator.style.marginBottom = 8f;
            content.Add(separator);
        }

        private static Label MakeInspectorSectionTitle(string text)
        {
            var title = new Label(text);
            title.style.fontSize = 10.5f;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.color = MutedColor;
            title.style.marginBottom = 5f;
            title.style.letterSpacing = 0.5f;
            return title;
        }

        private void UpdateInspectorTimeErrorLabel()
        {
            if (_inspectorTimeErrorLabel == null)
            {
                return;
            }

            var text = _inspectorTimeErrorText;
            if (string.IsNullOrEmpty(text) && TryGetSelectedNode(out var trackIndex, out var nodeIndex, out _) &&
                ActEditorValidation.TryGetTimeProblem(_problems, trackIndex, nodeIndex, out var problem))
            {
                text = "Error · " + problem.Message;
            }

            var hasError = !string.IsNullOrEmpty(text);
            _inspectorTimeErrorLabel.text = hasError ? "✗ " + text : string.Empty;
            _inspectorTimeErrorLabel.style.display = hasError ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void OnInspectorTimeFieldsChanged()
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null || _inspectorSerialized == null || _inspectorStartField == null || _inspectorLengthField == null)
            {
                return;
            }

            if (!TryGetSelectedNode(out var trackIndex, out var nodeIndex, out var node))
            {
                return;
            }

            var start = _inspectorStartField.value;
            var length = _inspectorLengthField.value;
            var error = ActNodeProperties.EditTime(_inspectorSerialized, trackIndex, nodeIndex, start, length);
            _inspectorTimeErrorText = error;
            UpdateInspectorTimeErrorLabel();

            if (error != null)
            {
                // 非法输入不写入资产：把控件恢复为当前生效值，并显示红色原因。
                _inspectorStartField.SetValueWithoutNotify(node.start);
                _inspectorLengthField.SetValueWithoutNotify(node.length);
                ShowFeedback("时间未修改：" + error, true);
                return;
            }

            ShowFeedback("已更新时间：轨道 " + (trackIndex + 1) + " · 节点 " + (nodeIndex + 1) +
                         " → start " + node.start.ToString("0.###") + " s / length " + node.length.ToString("0.###") + " s", false);
            ShowTimelineFeedback("属性面板已更新时间（一次撤销）：轨道 " + (trackIndex + 1) + " · 节点 " + (nodeIndex + 1) +
                                 " → start " + node.start.ToString("0.###") + " s / length " + node.length.ToString("0.###") + " s", false);
            RefreshTimeline(false);
            RefreshValidation();
            RefreshToolbar();
            RefreshInspectorMessages();
            _inspectorDerivedRefresh?.RefreshDerived();
        }

        /// <summary>
        /// 多选时的属性区：显示选中数量、节点清单与可做的批量动作（删除、复制、粘贴、创建副本、微移），
        /// 并列出选中节点的校验消息；单选后才能编辑字段。
        /// </summary>
        private void BuildMultiSelectionInspector(VisualElement content, ActAsset asset)
        {
            var title = new Label("已选中 " + _selection.Count + " 个节点");
            title.name = "ActInspectorMultiTitle";
            title.style.fontSize = 16f;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.color = TitleColor;
            content.Add(title);

            var meta = new Label("多选 · 批量操作；要编辑字段请单击其中一个节点。");
            meta.name = "ActInspectorMultiMeta";
            meta.style.fontSize = 10.5f;
            meta.style.color = AccentColor;
            meta.style.whiteSpace = WhiteSpace.Normal;
            meta.style.marginTop = 2f;
            meta.style.marginBottom = 8f;
            content.Add(meta);

            AddInspectorSeparator(content);
            content.Add(MakeInspectorSectionTitle("批量动作（每次操作为一个 Undo）"));
            var actions = new VisualElement();
            actions.name = "ActInspectorMultiActions";
            actions.style.flexDirection = FlexDirection.Row;
            actions.style.flexWrap = Wrap.Wrap;
            actions.style.marginBottom = 6f;

            var nudgeBack = new Button(() => NudgeSelectedNodes(-1, false)) { text = "← 微移", name = "ActMultiNudgeBack" };
            nudgeBack.tooltip = "把选中项按吸附步长向前（左）微移 " + FormatStep(_snapStep) + " s；按住 Shift 为 ×5。";
            StyleSmallButton(nudgeBack);
            actions.Add(nudgeBack);

            var nudgeForward = new Button(() => NudgeSelectedNodes(1, false)) { text = "微移 →", name = "ActMultiNudgeForward" };
            nudgeForward.tooltip = "把选中项按吸附步长向后（右）微移 " + FormatStep(_snapStep) + " s；按住 Shift 为 ×5。";
            StyleSmallButton(nudgeForward);
            actions.Add(nudgeForward);

            var copyButton = new Button(CopySelectedNodes) { text = "复制 (Ctrl+C)", name = "ActMultiCopy" };
            StyleSmallButton(copyButton);
            actions.Add(copyButton);

            var pasteButton = new Button(PasteClipboardAtPlayhead) { text = "粘贴 (Ctrl+V)", name = "ActMultiPaste" };
            pasteButton.tooltip = "从 Act 剪贴板粘贴到主选轨道与播放头时间；叠加重叠时整组后移。";
            StyleSmallButton(pasteButton);
            actions.Add(pasteButton);

            var duplicateButton = new Button(DuplicateSelectedNodes) { text = "创建副本 (Ctrl+D)", name = "ActMultiDuplicate" };
            StyleSmallButton(duplicateButton);
            actions.Add(duplicateButton);

            var deleteButton = new Button(DeleteSelectedNodes) { text = "删除 (Delete)", name = "ActMultiDelete" };
            StyleSmallButton(deleteButton);
            actions.Add(deleteButton);
            content.Add(actions);

            AddInspectorSeparator(content);
            content.Add(MakeInspectorSectionTitle("选中的节点"));
            var list = new VisualElement();
            list.name = "ActInspectorMultiList";
            for (var i = 0; i < _selection.Count; i++)
            {
                var reference = _selection[i];
                if (!ActSelectionEdits.TryGetNode(asset, reference, out var selectedNode))
                {
                    continue;
                }

                var descriptor = ActNodeRegistry.Find(selectedNode.GetType());
                var display = descriptor == null ? selectedNode.GetType().Name : descriptor.DisplayName;
                var isPrimary = reference.TrackIndex == _selectedTrack && reference.NodeIndex == _selectedNode;
                var row = new VisualElement();
                row.name = "ActMultiRow_" + reference.TrackIndex + "_" + reference.NodeIndex;
                row.tooltip = "点击设为单选并编辑该节点";
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.paddingLeft = 6f;
                row.style.paddingRight = 6f;
                row.style.paddingTop = 3f;
                row.style.paddingBottom = 3f;
                row.style.marginBottom = 2f;
                row.style.borderTopLeftRadius = 3f;
                row.style.borderTopRightRadius = 3f;
                row.style.borderBottomLeftRadius = 3f;
                row.style.borderBottomRightRadius = 3f;
                row.style.backgroundColor = isPrimary ? RowSelectedColor : RowColor;
                var label = new Label((isPrimary ? "▸ " : "  ") + display + " · 轨道 " + (reference.TrackIndex + 1) + " · 节点 " +
                                      (reference.NodeIndex + 1) + " · " + selectedNode.start.ToString("0.00") + "–" +
                                      selectedNode.End.ToString("0.00") + " s");
                label.style.fontSize = 10.5f;
                label.style.color = TitleColor;
                label.style.whiteSpace = WhiteSpace.Normal;
                label.style.flexShrink = 1f;
                row.Add(label);
                var target = reference;
                row.AddManipulator(new Clickable(() => SelectSingle(target)));
                list.Add(row);
            }

            content.Add(list);

            AddInspectorSeparator(content);
            _inspectorMessagesContainer = new VisualElement();
            _inspectorMessagesContainer.name = "ActInspectorMessages";
            content.Add(_inspectorMessagesContainer);
            RefreshInspectorMessages();
        }

        /// <summary>属性区时间字段下的校验 Error：优先显示刚刚被拒绝的输入原因，否则显示该节点当前的重叠/范围 Error。</summary>
        private void RefreshInspectorTimeProblem()
        {
            if (_inspectorTimeErrorLabel == null)
            {
                return;
            }

            UpdateInspectorTimeErrorLabel();
        }

        private void OnInspectorSerializedPropertyChanged(SerializedPropertyChangeEvent evt)
        {
            if (_inspectorSerialized == null || _session == null || _session.CurrentAsset == null)
            {
                return;
            }

            // 任意字段改动后，之前一次被拒绝的时间输入提示已过期；随后按当前数据重新显示重叠/范围 Error。
            _inspectorTimeErrorText = null;
            EditorUtility.SetDirty(_session.CurrentAsset);
            // 自定义绘制器可能经 SerializedProperty 修改了 length（如“将 length 设为自然时长”/Undo 后的值）：
            // 公共区的 start/length 输入框与序列化值保持同步（不触发再次提交）。
            if (_inspectorStartField != null || _inspectorLengthField != null)
            {
                if (TryGetSelectedNode(out _, out _, out var selectedNode))
                {
                    _inspectorStartField?.SetValueWithoutNotify(selectedNode.start);
                    _inspectorLengthField?.SetValueWithoutNotify(selectedNode.length);
                }
            }

            RefreshTimeline(false);
            RefreshValidation();
            RefreshToolbar();
            _inspectorDerivedRefresh?.RefreshDerived();
        }

        private void RefreshInspectorMessages()
        {
            if (_inspectorMessagesContainer == null)
            {
                return;
            }

            _inspectorMessagesContainer.Clear();
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null || _selection.Count == 0)
            {
                return;
            }

            var multi = _selection.Count > 1;
            _inspectorMessagesContainer.Add(MakeInspectorSectionTitle(multi ? "选中节点的校验" : "该节点的校验"));
            var count = 0;
            for (var i = 0; i < _problems.Count; i++)
            {
                var problem = _problems[i];
                if (!IsProblemForSelection(problem))
                {
                    continue;
                }

                var severity = !problem.IsError
                    ? "⚠ Warning · "
                    : (problem.BlocksPlayback ? "✗ Error（阻止整条预览）· " : "✗ Error（预览时跳过该节点）· ");
                var row = new Label(severity +
                                    (multi ? ActEditorValidation.FormatLocation(problem) + "：" : string.Empty) + problem.Message);
                row.name = "ActInspectorMessage_" + i;
                row.style.fontSize = 10.5f;
                row.style.color = problem.IsError ? DangerColor : WarningColor;
                row.style.whiteSpace = WhiteSpace.Normal;
                row.style.marginBottom = 3f;
                _inspectorMessagesContainer.Add(row);
                count++;
            }

            if (count == 0)
            {
                var ok = new Label(multi ? "✓ 选中的节点没有校验问题。" : "✓ 没有针对该节点的校验问题。");
                ok.name = "ActInspectorMessagesOk";
                ok.style.fontSize = 10.5f;
                ok.style.color = SuccessColor;
                _inspectorMessagesContainer.Add(ok);
            }
        }

        private bool IsProblemForSelection(ActProblem problem)
        {
            if (problem.TrackIndex < 0 || problem.NodeIndex < 0)
            {
                return false;
            }

            return ActSelectionEdits.Contains(_selection, new ActNodeRef(problem.TrackIndex, problem.NodeIndex));
        }
    }
}
