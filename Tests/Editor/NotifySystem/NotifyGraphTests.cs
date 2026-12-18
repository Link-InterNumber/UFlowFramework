using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace PowerCellStudio.Tests
{
    public class NotifyGraphTests
    {
        private enum Mail
        {
            Root = 1,
            Folder = 10,
            Unread = 20,
            Reward = 40
        }

        private enum TaskNode
        {
            Root = 3,
            Reward = 9
        }

        [Test]
        public void IndependentGraphs_DoNotShareStateRelationsOrListeners()
        {
            var first = new NotifyGraph();
            var second = new NotifyGraph();
            first.SetNotifyGroup<Mail>();
            second.SetNotifyGroup<Mail>();
            first.SetNodeParent(Mail.Unread, Mail.Root);
            var firstCalls = 0;
            var secondCalls = 0;
            first.Register(Mail.Unread, (on, count, value) => firstCalls++);
            second.Register(Mail.Unread, (on, count, value) => secondCalls++);

            first.SetNotify(Mail.Unread, true, 7);

            AssertState(first, Mail.Root, true, 1, 7);
            AssertState(second, Mail.Root, false, 0, 0);
            AssertState(second, Mail.Unread, false, 0, 0);
            Assert.That(second.GetChildren(Mail.Root), Is.Empty);
            Assert.That(firstCalls, Is.EqualTo(1));
            Assert.That(secondCalls, Is.Zero);

            first.ClearAll();
            second.SetNotify(Mail.Unread, true, 4);
            Assert.That(secondCalls, Is.EqualTo(1));
            AssertState(first, Mail.Unread, false, 0, 0);
        }

        [Test]
        public void EnumHierarchy_PropagatesActiveChildCountsAndValues()
        {
            var graph = new NotifyGraph();
            graph.SetNotifyGroup<Mail>();
            graph.SetNodeParent(Mail.Folder, Mail.Root);
            graph.SetNodeParent(Mail.Unread, Mail.Folder);
            graph.SetNodeParent(Mail.Reward, Mail.Folder);

            graph.SetNotify(Mail.Unread, true, 2);
            graph.SetNotify(Mail.Reward, true, 5);

            AssertState(graph, Mail.Folder, true, 2, 7);
            AssertState(graph, Mail.Root, true, 1, 7);
            Assert.That(graph.GetParent(Mail.Reward), Is.EqualTo(Mail.Folder));
            Assert.That(graph.GetChildren(Mail.Folder, true), Is.EquivalentTo(new[] { Mail.Unread, Mail.Reward }));
            Assert.That(graph.IsNotifyOn(Mail.Folder, out var count), Is.True);
            Assert.That(count, Is.EqualTo(2));

            graph.SetNotify(Mail.Unread, false);
            AssertState(graph, Mail.Folder, true, 1, 5);
            AssertState(graph, Mail.Root, true, 1, 5);
            graph.SetNotify(Mail.Reward, false);
            AssertState(graph, Mail.Folder, false, 0, 0);
            AssertState(graph, Mail.Root, false, 0, 0);
        }

        [Test]
        public void CrossGroup_CombinesBothKindsOfChildrenAndPropagatesUpdates()
        {
            var graph = new NotifyGraph();
            graph.SetNotifyGroup<Mail>();
            graph.SetNotifyGroup<TaskNode>();
            graph.SetNodeParent(Mail.Folder, Mail.Root);
            graph.SetNodeParent(Mail.Unread, Mail.Folder);
            graph.SetNodeParent(TaskNode.Reward, TaskNode.Root);
            graph.SetNodeParentCrossGroup(TaskNode.Root, Mail.Folder);

            graph.SetNotify(Mail.Unread, true, 2);
            graph.SetNotify(TaskNode.Reward, true, 5);
            AssertState(graph, Mail.Folder, true, 2, 7);
            AssertState(graph, Mail.Root, true, 1, 7);

            graph.SetNotify(TaskNode.Reward, false);
            AssertState(graph, Mail.Folder, true, 1, 2);
            AssertState(graph, Mail.Root, true, 1, 2);
        }

        [Test]
        public void RemovingActiveRelationships_UpdatesFormerParents()
        {
            var graph = new NotifyGraph();
            graph.SetNotifyGroup<Mail>();
            graph.SetNotifyGroup<TaskNode>();
            graph.SetNodeParent(Mail.Unread, Mail.Root);
            graph.SetNodeParentCrossGroup(TaskNode.Reward, Mail.Folder);
            graph.SetNotify(Mail.Unread, true, 2);
            graph.SetNotify(TaskNode.Reward, true, 5);

            graph.RemoveNodeParent(Mail.Unread);
            graph.RemoveNodeParentCrossGroup(TaskNode.Reward);
            AssertState(graph, Mail.Root, false, 0, 0);
            AssertState(graph, Mail.Folder, false, 0, 0);

            graph.SetNodeParentCrossGroup(TaskNode.Reward, Mail.Root);
            graph.RemoveNotifyGroup<TaskNode>();
            AssertState(graph, Mail.Root, false, 0, 0);
        }

        [Test]
        public void CrossGroup_ReparentingAndRemovingOneLinkKeepOtherLinks()
        {
            var graph = new NotifyGraph();
            graph.SetNotifyGroup<Mail>();
            graph.SetNotifyGroup<TaskNode>();
            graph.SetNodeParentCrossGroup(TaskNode.Root, Mail.Root);
            graph.SetNodeParentCrossGroup(TaskNode.Reward, Mail.Root);
            graph.SetNotify(TaskNode.Root, true, 2);
            graph.SetNotify(TaskNode.Reward, true, 5);

            graph.SetNodeParentCrossGroup(TaskNode.Reward, Mail.Folder);
            AssertState(graph, Mail.Root, true, 1, 2);
            AssertState(graph, Mail.Folder, true, 1, 5);
            graph.RemoveNodeParentCrossGroup(TaskNode.Root);
            AssertState(graph, Mail.Root, false, 0, 0);
            AssertState(graph, Mail.Folder, true, 1, 5);
        }

        [Test]
        public void CrossGroup_RemovingOneLinkStillRejectsReverseGroupCycle()
        {
            var graph = new NotifyGraph();
            graph.SetNotifyGroup<Mail>();
            graph.SetNotifyGroup<TaskNode>();
            graph.SetNodeParentCrossGroup(TaskNode.Root, Mail.Root);
            graph.SetNodeParentCrossGroup(TaskNode.Reward, Mail.Folder);
            graph.RemoveNodeParentCrossGroup(TaskNode.Root);

            LogAssert.Expect(LogType.Error, new Regex("forming a loop across groups"));
            graph.SetNodeParentCrossGroup(Mail.Root, TaskNode.Root);
            graph.SetNotify(TaskNode.Reward, true, 5);
            AssertState(graph, Mail.Folder, true, 1, 5);
        }

        [Test]
        public void TypeRegistration_UsesTranslatedIndexAndCanUnregister()
        {
            var graph = new NotifyGraph();
            var updates = new List<int>();
            OnNotifyChange callback = (on, count, value) => updates.Add(value);
            var index = Array.IndexOf((Mail[])Enum.GetValues(typeof(Mail)), Mail.Reward);

            graph.Register(typeof(Mail), index, callback);
            graph.SetNotify(Mail.Reward, true, 8);
            graph.GetNotifyInfo(typeof(Mail), index, out var isOn, out var count, out var value);

            Assert.That(graph.GetNotifyGroupCount(typeof(Mail)), Is.EqualTo(4));
            Assert.That(isOn, Is.True);
            Assert.That(count, Is.EqualTo(1));
            Assert.That(value, Is.EqualTo(8));
            Assert.That(updates, Is.EqualTo(new[] { 8 }));
            graph.UnRegister(typeof(Mail), index, callback);
            graph.SetNotify(Mail.Reward, true, 9);
            Assert.That(updates, Is.EqualTo(new[] { 8 }));
        }

        [Test]
        public void Manager_DelegatesExistingOperationsToItsDefaultGraph()
        {
            var manager = new NotifyManager();
            var isolated = new NotifyGraph();
            manager.SetNotifyGroup<Mail>();
            isolated.SetNotifyGroup<Mail>();
            manager.SetNodeParent(Mail.Unread, Mail.Root);
            isolated.SetNodeParent(Mail.Unread, Mail.Root);
            var calls = 0;
            manager.Register(Mail.Root, (on, count, value) => calls++);

            manager.SetNotify(Mail.Unread, true, 12);
            isolated.SetNotify(Mail.Unread, true, 12);
            manager.GetNotifyInfo(Mail.Root, out var isOn, out var count, out var value);
            isolated.GetNotifyInfo(Mail.Root, out var expectedOn, out var expectedCount, out var expectedValue);

            Assert.That((isOn, count, value), Is.EqualTo((expectedOn, expectedCount, expectedValue)));
            Assert.That(calls, Is.EqualTo(1));
            manager.ClearAll();
            AssertState(isolated, Mail.Root, true, 1, 12);
        }

        private static void AssertState<T>(NotifyGraph graph, T node, bool on, int count, int value) where T : Enum
        {
            graph.GetNotifyInfo(node, out var actualOn, out var actualCount, out var actualValue);
            Assert.That((actualOn, actualCount, actualValue), Is.EqualTo((on, count, value)));
        }
    }
}
