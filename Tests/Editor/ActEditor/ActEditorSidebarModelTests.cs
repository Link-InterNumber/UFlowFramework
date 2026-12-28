using System;
using System.Collections.Generic;
using NUnit.Framework;
using PowerCellStudio.Editor.Act;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 左栏页签纯状态模型的 NUnit 测试源（staging 稿，待 04 迁入既有 EditMode 测试程序集后编译并实跑）。
    /// 只依赖 NUnit 与生产类型；不引用任何引擎、编辑器或 UI 库类型。
    /// NUnit tests for the pure sidebar tab state model. Source only; compiled and run after 04 integrates it.
    /// </summary>
    public sealed class ActEditorSidebarModelTests
    {
        private const string InitialRoot = "Assets/Res/Act";

        // ---- 默认页签与恢复 -------------------------------------------------

        [Test]
        public void NewModel_WithMissingSessionValue_DefaultsToActFilesTab()
        {
            var store = new FakeSidebarSessionStore(null);
            var model = new ActEditorSidebarModel(store);

            Assert.That(model.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(model.Snapshot.ActiveTabLabel, Is.EqualTo("ACT 文件"));
            Assert.That(model.Snapshot.IsVisible(ActSidebarTab.ActFiles), Is.True);
            Assert.That(model.Snapshot.IsVisible(ActSidebarTab.NodeLibrary), Is.False);
            Assert.That(model.FileTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(model.FileTab.RootDirectoryDraft, Is.EqualTo(string.Empty));
            Assert.That(model.FileTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(model.NodeLibraryTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(model.NodeLibraryTab.Category, Is.Null);
            Assert.That(model.NodeLibraryTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(store.ReadCount, Is.EqualTo(1));
            Assert.That(store.Writes, Is.Empty);
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("Unknown")]
        [TestCase("actfiles")]
        [TestCase("NODELIBRARY")]
        [TestCase("NodeLibrary ")]
        [TestCase(" NodeLibrary")]
        [TestCase("Node")]
        [TestCase("1")]
        public void NewModel_WithInvalidSessionValue_FallsBackToActFilesTab(string persisted)
        {
            var store = new FakeSidebarSessionStore(persisted);
            var model = new ActEditorSidebarModel(store, InitialRoot);

            Assert.That(model.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(model.Snapshot.ActiveTabLabel, Is.EqualTo("ACT 文件"));
            Assert.That(model.Snapshot.IsVisible(ActSidebarTab.ActFiles), Is.True);
            Assert.That(model.Snapshot.IsVisible(ActSidebarTab.NodeLibrary), Is.False);
            Assert.That(store.Writes, Is.Empty);
        }

        [Test]
        public void NewModel_WithPersistedActFilesToken_StartsOnActFilesTab()
        {
            var store = new FakeSidebarSessionStore("ActFiles");
            var model = new ActEditorSidebarModel(store, InitialRoot);

            Assert.That(model.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(model.Snapshot.ActiveTabLabel, Is.EqualTo("ACT 文件"));
            Assert.That(model.FileTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(model.FileTab.RootDirectoryDraft, Is.EqualTo(InitialRoot));
            Assert.That(model.FileTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(model.NodeLibraryTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(model.NodeLibraryTab.Category, Is.Null);
            Assert.That(model.NodeLibraryTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(store.Writes, Is.Empty);
        }

        [Test]
        public void NewModel_WithPersistedNodeLibraryToken_RestoresActiveTabAndInitialLocalState()
        {
            var store = new FakeSidebarSessionStore("NodeLibrary");
            var model = new ActEditorSidebarModel(store, InitialRoot);

            Assert.That(model.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(model.Snapshot.ActiveTabLabel, Is.EqualTo("节点库"));
            Assert.That(model.Snapshot.IsVisible(ActSidebarTab.ActFiles), Is.False);
            Assert.That(model.Snapshot.IsVisible(ActSidebarTab.NodeLibrary), Is.True);
            Assert.That(model.FileTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(model.FileTab.RootDirectoryDraft, Is.EqualTo(InitialRoot));
            Assert.That(model.FileTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(model.NodeLibraryTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(model.NodeLibraryTab.Category, Is.Null);
            Assert.That(model.NodeLibraryTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(store.Writes, Is.Empty);
        }

        [Test]
        public void TryParseToken_WithMissingOrInvalidValue_ReturnsFalseAndFallsBackToActFiles()
        {
            Assert.That(ActSidebarTabs.TryParseToken(null, out var fromNull), Is.False);
            Assert.That(fromNull, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(ActSidebarTabs.TryParseToken("Settings", out var fromInvalid), Is.False);
            Assert.That(fromInvalid, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(ActSidebarTabs.ParseTokenOrDefault("NodeLibrary"), Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(ActSidebarTabs.ParseTokenOrDefault("node-library"), Is.EqualTo(ActSidebarTab.ActFiles));
        }

        [Test]
        public void TabLabelsAndTokens_AreFixed()
        {
            Assert.That(ActSidebarTabs.GetLabel(ActSidebarTab.ActFiles), Is.EqualTo("ACT 文件"));
            Assert.That(ActSidebarTabs.GetLabel(ActSidebarTab.NodeLibrary), Is.EqualTo("节点库"));
            Assert.That(ActSidebarTabs.ToToken(ActSidebarTab.ActFiles), Is.EqualTo("ActFiles"));
            Assert.That(ActSidebarTabs.ToToken(ActSidebarTab.NodeLibrary), Is.EqualTo("NodeLibrary"));
            Assert.That(ActSidebarTabs.ActFilesLabel, Is.EqualTo("ACT 文件"));
            Assert.That(ActSidebarTabs.NodeLibraryLabel, Is.EqualTo("节点库"));
            Assert.That(ActSidebarTabs.ActFilesToken, Is.EqualTo("ActFiles"));
            Assert.That(ActSidebarTabs.NodeLibraryToken, Is.EqualTo("NodeLibrary"));
        }

        [Test]
        public void UnknownTabArgument_IsRejectedByHelpers()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => { ActSidebarTabs.GetLabel((ActSidebarTab)99); });
            Assert.Throws<ArgumentOutOfRangeException>(() => { ActSidebarTabs.ToToken((ActSidebarTab)99); });
        }

        // ---- 切换结果与会话写入 ---------------------------------------------

        [Test]
        public void SelectTab_FromActFilesToNodeLibrary_ReturnsNewStateAndPersistsOnlyActiveTab()
        {
            var store = new FakeSidebarSessionStore(null);
            var model = new ActEditorSidebarModel(store, InitialRoot);
            var before = model.Snapshot;

            var change = model.SelectTab(ActSidebarTab.NodeLibrary);

            Assert.That(change.Changed, Is.True);
            Assert.That(change.PreviousTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(change.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(change.Snapshot.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(change.Snapshot.ActiveTabLabel, Is.EqualTo("节点库"));
            Assert.That(change.Snapshot.IsVisible(ActSidebarTab.ActFiles), Is.False);
            Assert.That(change.Snapshot.IsVisible(ActSidebarTab.NodeLibrary), Is.True);
            Assert.That(change.Snapshot.FileTab.SearchText, Is.EqualTo(before.FileTab.SearchText));
            Assert.That(change.Snapshot.FileTab.RootDirectoryDraft, Is.EqualTo(InitialRoot));
            Assert.That(change.Snapshot.NodeLibraryTab.Category, Is.Null);
            Assert.That(model.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(before.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(store.Writes, Is.EqualTo(new[] { "NodeLibrary" }));
            Assert.That(store.ReadCount, Is.EqualTo(1));
        }

        [Test]
        public void SwitchToNodeLibraryAndBack_PreservesFileSearchRootDraftAndScroll()
        {
            var store = new FakeSidebarSessionStore(null);
            var model = new ActEditorSidebarModel(store, InitialRoot);
            var fileScroll = new ActSidebarScrollOffset(0f, 148f);
            model.SetFileSearch("slash");
            model.SetFileRootDirectoryDraft("Assets/Res/Act/Design");
            model.SetFileScroll(fileScroll);

            model.SelectTab(ActSidebarTab.NodeLibrary);
            var back = model.SelectTab(ActSidebarTab.ActFiles);

            Assert.That(back.Changed, Is.True);
            Assert.That(back.PreviousTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(back.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(back.Snapshot.FileTab.SearchText, Is.EqualTo("slash"));
            Assert.That(back.Snapshot.FileTab.RootDirectoryDraft, Is.EqualTo("Assets/Res/Act/Design"));
            Assert.That(back.Snapshot.FileTab.Scroll, Is.EqualTo(fileScroll));
            Assert.That(back.Snapshot.NodeLibraryTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(back.Snapshot.NodeLibraryTab.Category, Is.Null);
            Assert.That(back.Snapshot.NodeLibraryTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(store.Writes, Is.EqualTo(new[] { "NodeLibrary", "ActFiles" }));
        }

        [Test]
        public void SwitchToActFilesAndBack_PreservesNodeSearchCategoryAndScroll()
        {
            var store = new FakeSidebarSessionStore("NodeLibrary");
            var model = new ActEditorSidebarModel(store, InitialRoot);
            var nodeScroll = new ActSidebarScrollOffset(0f, 276f);
            model.SetNodeLibrarySearch("damage");
            model.SetNodeLibraryCategory("战斗");
            model.SetNodeLibraryScroll(nodeScroll);

            model.SelectTab(ActSidebarTab.ActFiles);
            var back = model.SelectTab(ActSidebarTab.NodeLibrary);

            Assert.That(back.Changed, Is.True);
            Assert.That(back.PreviousTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(back.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(back.Snapshot.NodeLibraryTab.SearchText, Is.EqualTo("damage"));
            Assert.That(back.Snapshot.NodeLibraryTab.Category, Is.EqualTo("战斗"));
            Assert.That(back.Snapshot.NodeLibraryTab.IsAllCategories, Is.False);
            Assert.That(back.Snapshot.NodeLibraryTab.Scroll, Is.EqualTo(nodeScroll));
            Assert.That(back.Snapshot.FileTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(back.Snapshot.FileTab.RootDirectoryDraft, Is.EqualTo(InitialRoot));
            Assert.That(back.Snapshot.FileTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(store.Writes, Is.EqualTo(new[] { "ActFiles", "NodeLibrary" }));
        }

        [Test]
        public void SwitchingTabsRepeatedly_PreservesBothTabsStateAndWritesOnlyActualChanges()
        {
            var store = new FakeSidebarSessionStore(null);
            var model = new ActEditorSidebarModel(store, InitialRoot);
            model.SetFileSearch("hero");
            model.SetFileRootDirectoryDraft("Assets/Res/ActDraft");
            model.SetFileScroll(new ActSidebarScrollOffset(0f, 96f));
            model.SetNodeLibrarySearch("audio");
            model.SetNodeLibraryCategory("音频");
            model.SetNodeLibraryScroll(new ActSidebarScrollOffset(0f, 184f));

            for (var i = 0; i < 3; i++)
            {
                model.SelectTab(ActSidebarTab.NodeLibrary);
                model.SelectTab(ActSidebarTab.NodeLibrary);
                var nodeActive = model.Snapshot;
                Assert.That(nodeActive.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
                Assert.That(nodeActive.NodeLibraryTab.SearchText, Is.EqualTo("audio"));
                Assert.That(nodeActive.NodeLibraryTab.Category, Is.EqualTo("音频"));
                Assert.That(nodeActive.NodeLibraryTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 184f)));
                Assert.That(nodeActive.FileTab.SearchText, Is.EqualTo("hero"));
                Assert.That(nodeActive.FileTab.RootDirectoryDraft, Is.EqualTo("Assets/Res/ActDraft"));
                Assert.That(nodeActive.FileTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 96f)));

                model.SelectTab(ActSidebarTab.ActFiles);
                model.SelectTab(ActSidebarTab.ActFiles);
                var fileActive = model.Snapshot;
                Assert.That(fileActive.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
                Assert.That(fileActive.FileTab.SearchText, Is.EqualTo("hero"));
                Assert.That(fileActive.FileTab.RootDirectoryDraft, Is.EqualTo("Assets/Res/ActDraft"));
                Assert.That(fileActive.FileTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 96f)));
                Assert.That(fileActive.NodeLibraryTab.SearchText, Is.EqualTo("audio"));
                Assert.That(fileActive.NodeLibraryTab.Category, Is.EqualTo("音频"));
                Assert.That(fileActive.NodeLibraryTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 184f)));
            }

            Assert.That(
                store.Writes,
                Is.EqualTo(new[] { "NodeLibrary", "ActFiles", "NodeLibrary", "ActFiles", "NodeLibrary", "ActFiles" }));
        }

        [Test]
        public void FileAndNodeStates_DoNotCrossWrite()
        {
            var model = new ActEditorSidebarModel(new FakeSidebarSessionStore(null), InitialRoot);
            var fileScroll = new ActSidebarScrollOffset(0f, 64f);
            var nodeScroll = new ActSidebarScrollOffset(0f, 320f);

            model.SetFileSearch("file-query");
            model.SetFileRootDirectoryDraft("Assets/Res/FileDraft");
            model.SetFileScroll(fileScroll);
            model.SetNodeLibrarySearch("node-query");
            model.SetNodeLibraryCategory("战斗");
            model.SetNodeLibraryScroll(nodeScroll);

            var snapshot = model.Snapshot;
            Assert.That(snapshot.FileTab.SearchText, Is.EqualTo("file-query"));
            Assert.That(snapshot.FileTab.RootDirectoryDraft, Is.EqualTo("Assets/Res/FileDraft"));
            Assert.That(snapshot.FileTab.Scroll, Is.EqualTo(fileScroll));
            Assert.That(snapshot.NodeLibraryTab.SearchText, Is.EqualTo("node-query"));
            Assert.That(snapshot.NodeLibraryTab.Category, Is.EqualTo("战斗"));
            Assert.That(snapshot.NodeLibraryTab.Scroll, Is.EqualTo(nodeScroll));

            model.SetNodeLibrarySearch("node-query-2");
            model.SetNodeLibraryCategory("音频");
            model.SetNodeLibraryScroll(new ActSidebarScrollOffset(0f, 411f));
            Assert.That(model.FileTab.SearchText, Is.EqualTo("file-query"));
            Assert.That(model.FileTab.RootDirectoryDraft, Is.EqualTo("Assets/Res/FileDraft"));
            Assert.That(model.FileTab.Scroll, Is.EqualTo(fileScroll));
            Assert.That(model.NodeLibraryTab.SearchText, Is.EqualTo("node-query-2"));
            Assert.That(model.NodeLibraryTab.Category, Is.EqualTo("音频"));
            Assert.That(model.NodeLibraryTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 411f)));

            model.SetFileSearch("file-query-2");
            model.SetFileRootDirectoryDraft("Assets/Res/FileDraft2");
            model.SetFileScroll(new ActSidebarScrollOffset(0f, 12f));
            Assert.That(model.NodeLibraryTab.SearchText, Is.EqualTo("node-query-2"));
            Assert.That(model.NodeLibraryTab.Category, Is.EqualTo("音频"));
            Assert.That(model.NodeLibraryTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 411f)));
            Assert.That(model.FileTab.SearchText, Is.EqualTo("file-query-2"));
            Assert.That(model.FileTab.RootDirectoryDraft, Is.EqualTo("Assets/Res/FileDraft2"));
            Assert.That(model.FileTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 12f)));
        }

        // ---- 重复选择当前页签 -------------------------------------------------

        [Test]
        public void ReselectingCurrentActFilesTab_IsNoOpAndPreservesBothTabsState()
        {
            var store = new FakeSidebarSessionStore(null);
            var model = new ActEditorSidebarModel(store, InitialRoot);
            var fileScroll = new ActSidebarScrollOffset(0f, 88f);
            model.SetFileSearch("door");
            model.SetFileRootDirectoryDraft("Assets/Res/DoorDraft");
            model.SetFileScroll(fileScroll);
            model.SetNodeLibrarySearch("audio");
            model.SetNodeLibraryCategory("音频");
            model.SetNodeLibraryScroll(new ActSidebarScrollOffset(0f, 40f));

            var reselect = model.SelectTab(ActSidebarTab.ActFiles);

            Assert.That(reselect.Changed, Is.False);
            Assert.That(reselect.PreviousTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(reselect.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(reselect.Snapshot.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(reselect.Snapshot.FileTab.SearchText, Is.EqualTo("door"));
            Assert.That(reselect.Snapshot.FileTab.RootDirectoryDraft, Is.EqualTo("Assets/Res/DoorDraft"));
            Assert.That(reselect.Snapshot.FileTab.Scroll, Is.EqualTo(fileScroll));
            Assert.That(reselect.Snapshot.NodeLibraryTab.SearchText, Is.EqualTo("audio"));
            Assert.That(reselect.Snapshot.NodeLibraryTab.Category, Is.EqualTo("音频"));
            Assert.That(reselect.Snapshot.NodeLibraryTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 40f)));
            Assert.That(model.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(store.Writes, Is.Empty);
        }

        [Test]
        public void ReselectingCurrentNodeLibraryTab_IsNoOpAndPreservesBothTabsState()
        {
            var store = new FakeSidebarSessionStore("NodeLibrary");
            var model = new ActEditorSidebarModel(store, InitialRoot);
            var nodeScroll = new ActSidebarScrollOffset(0f, 132f);
            model.SetFileSearch("keep");
            model.SetFileScroll(new ActSidebarScrollOffset(0f, 24f));
            model.SetNodeLibrarySearch("keep-node");
            model.SetNodeLibraryCategory("音频");
            model.SetNodeLibraryScroll(nodeScroll);

            var reselect = model.SelectTab(ActSidebarTab.NodeLibrary);

            Assert.That(reselect.Changed, Is.False);
            Assert.That(reselect.PreviousTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(reselect.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(reselect.Snapshot.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(reselect.Snapshot.NodeLibraryTab.SearchText, Is.EqualTo("keep-node"));
            Assert.That(reselect.Snapshot.NodeLibraryTab.Category, Is.EqualTo("音频"));
            Assert.That(reselect.Snapshot.NodeLibraryTab.Scroll, Is.EqualTo(nodeScroll));
            Assert.That(reselect.Snapshot.FileTab.SearchText, Is.EqualTo("keep"));
            Assert.That(reselect.Snapshot.FileTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 24f)));
            Assert.That(store.Writes, Is.Empty);
        }

        [Test]
        public void LocalStateEdits_DoNotTouchSessionStore()
        {
            var store = new FakeSidebarSessionStore(null);
            var model = new ActEditorSidebarModel(store, InitialRoot);

            model.SetFileSearch("a");
            model.SetFileRootDirectoryDraft("Assets/Res/Draft");
            model.SetFileScroll(new ActSidebarScrollOffset(0f, 30f));
            model.SetNodeLibrarySearch("b");
            model.SetNodeLibraryCategory("音频");
            model.SetNodeLibraryScroll(new ActSidebarScrollOffset(0f, 90f));

            Assert.That(store.Writes, Is.Empty);
            Assert.That(store.ReadCount, Is.EqualTo(1));
            Assert.That(store.StoredToken, Is.Null);
        }

        // ---- 新窗口实例：只恢复活动页签，局部状态重置 -------------------------

        [Test]
        public void NewWindowModel_FromSamePersistedNodeLibrary_RestoresOnlyActiveTab()
        {
            var store = new FakeSidebarSessionStore(null);
            var first = new ActEditorSidebarModel(store, InitialRoot);
            first.SetFileSearch("door");
            first.SetFileRootDirectoryDraft("Assets/Res/DoorDraft");
            first.SetFileScroll(new ActSidebarScrollOffset(0f, 140f));
            first.SetNodeLibrarySearch("audio");
            first.SetNodeLibraryCategory("音频");
            first.SetNodeLibraryScroll(new ActSidebarScrollOffset(0f, 260f));
            first.SelectTab(ActSidebarTab.NodeLibrary);

            var second = new ActEditorSidebarModel(store, "Assets/Res/ActNext");

            Assert.That(second.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(second.Snapshot.ActiveTabLabel, Is.EqualTo("节点库"));
            Assert.That(second.FileTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(second.FileTab.RootDirectoryDraft, Is.EqualTo("Assets/Res/ActNext"));
            Assert.That(second.FileTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(second.NodeLibraryTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(second.NodeLibraryTab.Category, Is.Null);
            Assert.That(second.NodeLibraryTab.IsAllCategories, Is.True);
            Assert.That(second.NodeLibraryTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(store.Writes, Is.EqualTo(new[] { "NodeLibrary" }));
            Assert.That(store.ReadCount, Is.EqualTo(2));

            // 第一个窗口仍是它自己的实例状态；同一会话只共享活动页签的持久值。
            Assert.That(first.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(first.FileTab.SearchText, Is.EqualTo("door"));
            Assert.That(first.FileTab.RootDirectoryDraft, Is.EqualTo("Assets/Res/DoorDraft"));
            Assert.That(first.FileTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 140f)));
            Assert.That(first.NodeLibraryTab.SearchText, Is.EqualTo("audio"));
            Assert.That(first.NodeLibraryTab.Category, Is.EqualTo("音频"));
            Assert.That(first.NodeLibraryTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 260f)));
        }

        [Test]
        public void NewWindowModel_FromSamePersistedActFiles_RestoresOnlyActiveTab()
        {
            var store = new FakeSidebarSessionStore(null);
            var first = new ActEditorSidebarModel(store, InitialRoot);
            first.SetFileSearch("door");
            first.SetFileRootDirectoryDraft("Assets/Res/DoorDraft");
            first.SetFileScroll(new ActSidebarScrollOffset(0f, 140f));
            first.SetNodeLibrarySearch("audio");
            first.SetNodeLibraryCategory("音频");
            first.SetNodeLibraryScroll(new ActSidebarScrollOffset(0f, 260f));
            first.SelectTab(ActSidebarTab.NodeLibrary);
            first.SelectTab(ActSidebarTab.ActFiles);

            var second = new ActEditorSidebarModel(store, InitialRoot);

            Assert.That(second.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(second.Snapshot.ActiveTabLabel, Is.EqualTo("ACT 文件"));
            Assert.That(second.FileTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(second.FileTab.RootDirectoryDraft, Is.EqualTo(InitialRoot));
            Assert.That(second.FileTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(second.NodeLibraryTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(second.NodeLibraryTab.Category, Is.Null);
            Assert.That(second.NodeLibraryTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(store.Writes, Is.EqualTo(new[] { "NodeLibrary", "ActFiles" }));
            Assert.That(store.ReadCount, Is.EqualTo(2));

            Assert.That(first.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(first.FileTab.SearchText, Is.EqualTo("door"));
            Assert.That(first.FileTab.RootDirectoryDraft, Is.EqualTo("Assets/Res/DoorDraft"));
            Assert.That(first.FileTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 140f)));
            Assert.That(first.NodeLibraryTab.SearchText, Is.EqualTo("audio"));
            Assert.That(first.NodeLibraryTab.Category, Is.EqualTo("音频"));
            Assert.That(first.NodeLibraryTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 260f)));
        }

        // ---- 快照隔离、多窗口与防御式边界 -------------------------------------

        [Test]
        public void Snapshots_AreImmutableViews_NotAffectedByLaterEditsOrSwitches()
        {
            var model = new ActEditorSidebarModel(new FakeSidebarSessionStore(null), InitialRoot);
            model.SetFileSearch("before");
            model.SetNodeLibrarySearch("node-before");
            var before = model.Snapshot;

            var change = model.SelectTab(ActSidebarTab.NodeLibrary);
            model.SetFileSearch("after");
            model.SetNodeLibrarySearch("node-after");
            model.SetFileScroll(new ActSidebarScrollOffset(0f, 200f));

            Assert.That(change.Changed, Is.True);
            Assert.That(before.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(before.FileTab.SearchText, Is.EqualTo("before"));
            Assert.That(before.FileTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(before.NodeLibraryTab.SearchText, Is.EqualTo("node-before"));
            Assert.That(change.Snapshot.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(change.Snapshot.FileTab.SearchText, Is.EqualTo("before"));
            Assert.That(change.Snapshot.NodeLibraryTab.SearchText, Is.EqualTo("node-before"));
            Assert.That(change.Snapshot.FileTab.Scroll, Is.EqualTo(ActSidebarScrollOffset.Zero));
            Assert.That(model.Snapshot.FileTab.SearchText, Is.EqualTo("after"));
            Assert.That(model.Snapshot.NodeLibraryTab.SearchText, Is.EqualTo("node-after"));
            Assert.That(model.Snapshot.FileTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 200f)));
        }

        [Test]
        public void TwoWindowModels_ShareOnlyThePersistedActiveTab()
        {
            var store = new FakeSidebarSessionStore(null);
            var windowA = new ActEditorSidebarModel(store, InitialRoot);
            var windowB = new ActEditorSidebarModel(store, InitialRoot);
            windowA.SetFileSearch("a");
            windowB.SetFileSearch("b");

            windowA.SelectTab(ActSidebarTab.NodeLibrary);

            Assert.That(store.Writes, Is.EqualTo(new[] { "NodeLibrary" }));
            Assert.That(windowA.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(windowB.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(windowA.FileTab.SearchText, Is.EqualTo("a"));
            Assert.That(windowB.FileTab.SearchText, Is.EqualTo("b"));

            var windowC = new ActEditorSidebarModel(store, InitialRoot);
            Assert.That(windowC.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(windowC.FileTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(windowB.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
        }

        [Test]
        public void Constructor_WithNullSessionStore_ThrowsArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() => { new ActEditorSidebarModel(null); });
        }

        [Test]
        public void Constructor_WithNullInitialRootDraft_UsesEmptyDraft()
        {
            var model = new ActEditorSidebarModel(new FakeSidebarSessionStore(null), null);

            Assert.That(model.FileTab.RootDirectoryDraft, Is.EqualTo(string.Empty));
        }

        [Test]
        public void NullAndEmptyTextInputs_AreNormalized()
        {
            var model = new ActEditorSidebarModel(new FakeSidebarSessionStore(null), InitialRoot);
            model.SetFileSearch("x");
            model.SetNodeLibrarySearch("y");
            model.SetNodeLibraryCategory("战斗");
            model.SetFileRootDirectoryDraft("Assets/Res/Draft");

            model.SetFileSearch(null);
            model.SetNodeLibrarySearch(null);
            model.SetFileRootDirectoryDraft(null);
            model.SetNodeLibraryCategory(null);

            Assert.That(model.FileTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(model.NodeLibraryTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(model.FileTab.RootDirectoryDraft, Is.EqualTo(string.Empty));
            Assert.That(model.NodeLibraryTab.Category, Is.Null);
            Assert.That(model.NodeLibraryTab.IsAllCategories, Is.True);

            model.SetNodeLibraryCategory("战斗");
            Assert.That(model.NodeLibraryTab.IsAllCategories, Is.False);
            model.SetNodeLibraryCategory(string.Empty);
            Assert.That(model.NodeLibraryTab.Category, Is.Null);
            Assert.That(model.NodeLibraryTab.IsAllCategories, Is.True);
        }

        [Test]
        public void SelectTab_WithUndefinedTab_ThrowsAndLeavesModelAndSessionUnchanged()
        {
            var store = new FakeSidebarSessionStore(null);
            var model = new ActEditorSidebarModel(store, InitialRoot);
            model.SetFileSearch("keep");

            Assert.Throws<ArgumentOutOfRangeException>(() => { model.SelectTab((ActSidebarTab)99); });

            Assert.That(model.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(model.FileTab.SearchText, Is.EqualTo("keep"));
            Assert.That(store.Writes, Is.Empty);
        }

        [Test]
        public void SelectTab_WhenSessionWriteFails_LeavesCurrentTabAndLocalStateUnchanged()
        {
            var store = new FakeSidebarSessionStore(null)
            {
                WriteFailure = new InvalidOperationException("session write failed")
            };
            var model = new ActEditorSidebarModel(store, InitialRoot);
            model.SetFileSearch("keep");
            model.SetFileScroll(new ActSidebarScrollOffset(0f, 32f));

            var exception = Assert.Throws<InvalidOperationException>(() => { model.SelectTab(ActSidebarTab.NodeLibrary); });

            Assert.That(exception.Message, Is.EqualTo("session write failed"));
            Assert.That(model.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(model.FileTab.SearchText, Is.EqualTo("keep"));
            Assert.That(model.FileTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 32f)));
            Assert.That(store.Writes, Is.Empty);

            store.WriteFailure = null;
            var retry = model.SelectTab(ActSidebarTab.NodeLibrary);

            Assert.That(retry.Changed, Is.True);
            Assert.That(retry.PreviousTab, Is.EqualTo(ActSidebarTab.ActFiles));
            Assert.That(retry.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(model.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary));
            Assert.That(model.FileTab.SearchText, Is.EqualTo("keep"));
            Assert.That(model.FileTab.Scroll, Is.EqualTo(new ActSidebarScrollOffset(0f, 32f)));
            Assert.That(store.Writes, Is.EqualTo(new[] { "NodeLibrary" }));
        }

        /// <summary>
        /// 会话存储接口的内存假实现：只保存一个活动页签 token，并记录读写次数与写入序列，
        /// 用来证明局部状态从未经由该接口落盘，且只有真正切换页签才写入。
        /// </summary>
        private sealed class FakeSidebarSessionStore : IActSidebarSessionStore
        {
            private readonly List<string> _writes = new List<string>();

            public FakeSidebarSessionStore(string storedToken)
            {
                StoredToken = storedToken;
            }

            /// <summary>模拟会话里当前保存的原始值；null 表示没有记录。</summary>
            public string StoredToken { get; set; }

            /// <summary>模拟写入失败；非 null 时写方法抛出该异常且不记录写入。</summary>
            public Exception WriteFailure { get; set; }

            /// <summary>读取次数。</summary>
            public int ReadCount { get; private set; }

            /// <summary>所有成功写入的 token，按发生顺序。</summary>
            public IReadOnlyList<string> Writes => _writes;

            public string ReadActiveTabToken()
            {
                ReadCount++;
                return StoredToken;
            }

            public void WriteActiveTabToken(string token)
            {
                if (WriteFailure != null)
                {
                    throw WriteFailure;
                }

                _writes.Add(token);
                StoredToken = token;
            }
        }
    }
}
