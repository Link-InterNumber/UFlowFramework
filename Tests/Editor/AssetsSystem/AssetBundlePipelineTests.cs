using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PowerCellStudio.Tests
{
    public class AssetBundlePipelineTests
    {
        private readonly List<Object> _createdObjects = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            for (var i = 0; i < _createdObjects.Count; i++)
            {
                if (_createdObjects[i]) Object.DestroyImmediate(_createdObjects[i]);
            }
            _createdObjects.Clear();
        }

        private T Track<T>(T obj) where T : Object
        {
            _createdObjects.Add(obj);
            return obj;
        }

        [Test]
        public void LoadPlan_MergesSamePathTypesAndCountsDistinctAssets()
        {
            var plan = new LoadPlan();
            plan.AddPlan("bundle", "asset", typeof(Texture2D));
            plan.AddPlan("bundle", "asset", typeof(Texture2D));
            Assert.That(plan.GetRefCount("bundle"), Is.EqualTo(1));

            plan.AddPlan("bundle", "asset", typeof(Sprite));
            Assert.That(plan.GetRefCount("bundle"), Is.EqualTo(1));
            Assert.That(plan.TryGetPlan("bundle", out var entries), Is.True);
            Assert.That(entries.Count, Is.EqualTo(1));
            foreach (var entry in entries)
            {
                Assert.That(entry.Item1, Is.EqualTo("asset"));
                Assert.That(entry.Item2, Is.EqualTo(typeof(Object)));
            }

            Assert.That(plan.TryMergePlanType("bundle", "asset", typeof(Texture2D)), Is.True);
            Assert.That(plan.GetRefCount("bundle"), Is.EqualTo(1));

            plan.AddPlan("bundle", "asset2", typeof(Texture2D));
            Assert.That(plan.GetRefCount("bundle"), Is.EqualTo(2));
            plan.RemovePlan("bundle", "asset");
            Assert.That(plan.GetRefCount("bundle"), Is.EqualTo(1));
            plan.ClearPlan("bundle");
            Assert.That(plan.GetRefCount("bundle"), Is.EqualTo(0));
            Assert.That(plan.TryGetPlan("bundle", out _), Is.False);
        }

        [Test]
        public void CacheRef_IgnoresNonPositiveCountsAndClampsAtZero()
        {
            var asset = Track(new Texture2D(1, 1));
            var cache = new LoadedCache<Object>();
            cache.AddCache("asset", asset, 0);
            Assert.That(cache.IsLoaded("asset"), Is.True);
            Assert.That(cache.GetRefCount("asset"), Is.EqualTo(0));

            cache.AddRef("asset", -1);
            cache.AddRef("asset", 0);
            Assert.That(cache.GetRefCount("asset"), Is.EqualTo(0));

            cache.AddRef("asset", 2);
            Assert.That(cache.GetRefCount("asset"), Is.EqualTo(2));
            Assert.That(cache.TryDelRef("asset", 0, out _), Is.False);
            Assert.That(cache.TryDelRef("asset", 1, out _), Is.False);
            Assert.That(cache.GetRefCount("asset"), Is.EqualTo(1));
            Assert.That(cache.TryDelRef("asset", 5, out var removed), Is.True);
            Assert.That(removed, Is.SameAs(asset));
            Assert.That(cache.GetRefCount("asset"), Is.EqualTo(0));

            cache.AddRef("asset", 1);
            Assert.That(cache.GetRefCount("asset"), Is.EqualTo(1));
            cache.AddRef("missing", 1);
            Assert.That(cache.GetRefCount("missing"), Is.EqualTo(0));
        }

        [Test]
        public void AssetLoadingHolder_CompletesMatchingHandlersWithAssetAndFailsMismatchedHandlers()
        {
            var holder = new AssetLoadingHolder();
            var texture = Track(new Texture2D(1, 1));
            var matching = new LoaderYieldInstruction<Texture2D>("asset");
            var alsoMatching = new LoaderYieldInstruction<Object>("asset");
            var mismatched = new LoaderYieldInstruction<Sprite>("asset");
            var matchingSucceeded = false;
            var alsoMatchingSucceeded = false;
            var mismatchedFailed = false;
            matching.OnLoadSuccess(_ => matchingSucceeded = true);
            alsoMatching.OnLoadSuccess(_ => alsoMatchingSucceeded = true);
            mismatched.OnLoadFailed(() => mismatchedFailed = true);

            holder.AddLoadingHandle("asset", matching);
            holder.AddLoadingHandle("asset", alsoMatching);
            holder.AddLoadingHandle("asset", mismatched);
            Assert.That(holder.IsLoading("asset"), Is.True);

            var refCount = holder.SetLoaded("asset", texture);
            Assert.That(refCount, Is.EqualTo(2));
            Assert.That(holder.IsLoading("asset"), Is.False);
            Assert.That(matchingSucceeded, Is.True);
            Assert.That(alsoMatchingSucceeded, Is.True);
            Assert.That(mismatchedFailed, Is.True);
            Assert.That(mismatched.isDone, Is.True);
            Assert.That(mismatched.asset, Is.Null);
        }

        [Test]
        public void AssetLoadingHolder_NullAssetFailsEveryHandlerWithoutAddingReferences()
        {
            var holder = new AssetLoadingHolder();
            var first = new LoaderYieldInstruction<Texture2D>("asset");
            var second = new LoaderYieldInstruction<Texture2D>("asset");
            var firstFailed = false;
            var secondFailed = false;
            first.OnLoadFailed(() => firstFailed = true);
            second.OnLoadFailed(() => secondFailed = true);
            holder.AddLoadingHandle("asset", first);
            holder.AddLoadingHandle("asset", second);

            var refCount = holder.SetLoaded("asset", null);
            Assert.That(refCount, Is.EqualTo(0));
            Assert.That(firstFailed, Is.True);
            Assert.That(secondFailed, Is.True);
            Assert.That(holder.IsLoading("asset"), Is.False);
        }

        [Test]
        public void RemovedAssetHolder_RecycleRemovesQueueEntryAndDuplicatePushIsIgnored()
        {
            var go = Track(new GameObject("RemovedAssetHolderTest"));
            var holder = go.AddComponent<RemovedAssetHolder>();
            holder.Push("bundle", null, 10f);
            Assert.That(holder.IsHolding("bundle"), Is.True);
            holder.Push("bundle", null, 10f);
            Assert.That(holder.TryGetBundle("bundle", out var bundle), Is.True);
            Assert.That(bundle, Is.Null);
            Assert.That(holder.IsHolding("bundle"), Is.False);
            Assert.DoesNotThrow(() => holder.LateUpdate());
            Assert.DoesNotThrow(() => holder.Clear());
        }

        [Test]
        public void RemovedAssetHolder_ExpiredEntryIsRemovedByLateUpdate()
        {
            var go = Track(new GameObject("RemovedAssetHolderExpiryTest"));
            var holder = go.AddComponent<RemovedAssetHolder>();
            holder.Push("bundle", null, -1f);
            Assert.That(holder.IsHolding("bundle"), Is.True);

            holder.LateUpdate();
            Assert.That(holder.IsHolding("bundle"), Is.False);
            Assert.That(holder.TryGetBundle("bundle", out _), Is.False);
        }

        [Test]
        public void BundleLoadingHolder_ClearFailsPendingBundleRequests()
        {
            var holder = new BundleLoadingHolder();
            var request = holder.AddLoadingHandle("bundle", null);
            var completed = false;
            var completedBundle = new AssetBundle[1];
            request.OnLoadCompleted((bundle, _) =>
            {
                completed = true;
                completedBundle[0] = bundle;
            });
            Assert.That(holder.IsLoading("bundle"), Is.True);

            holder.Clear();
            Assert.That(holder.IsLoading("bundle"), Is.False);
            Assert.That(request.isDone, Is.True);
            Assert.That(request.asset, Is.Null);
            Assert.That(completed, Is.True);
            Assert.That(completedBundle[0], Is.Null);
        }

        [Test]
        public void BundleDependenceMap_WithoutManifestReturnsEmptyDependencies()
        {
            var map = new BundleDependenceMap(null);
            Assert.That(map.GetBundleDependencies("bundle"), Is.Empty);
            Assert.That(map.GetBundleDependencies(string.Empty), Is.Empty);
        }
    }
}
