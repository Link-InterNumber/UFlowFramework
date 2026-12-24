using System;
using NUnit.Framework;
using PowerCellStudio.Editor.Act;
using UnityEditor;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// Points the shared Act root setting at a per-test project folder and restores the
    /// previous effective root afterwards so test runs never leave configured paths behind.
    /// </summary>
    public abstract class ActEditorTestBase
    {
        protected string OriginalRoot { get; private set; }
        protected string TempRoot { get; private set; }
        protected ActEditorSettings Settings { get; private set; }

        [SetUp]
        public void BaseSetUp()
        {
            Selection.activeObject = null;
            Settings = ActEditorSettings.Load();
            OriginalRoot = Settings.ActRootDirectory;
            TempRoot = "Assets/__ActEditorTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(TempRoot));
            Assert.That(Settings.TrySetRootDirectory(TempRoot, out var error), Is.True, error);
        }

        [TearDown]
        public void BaseTearDown()
        {
            Selection.activeObject = null;
            if (AssetDatabase.IsValidFolder(TempRoot))
            {
                AssetDatabase.DeleteAsset(TempRoot);
            }

            AssetDatabase.Refresh();
            Assert.That(Settings.TrySetRootDirectory(OriginalRoot, out var error), Is.True, error);
            Assert.That(Settings.ActRootDirectory, Is.EqualTo(OriginalRoot));
        }
    }
}
