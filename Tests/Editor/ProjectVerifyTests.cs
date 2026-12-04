using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OneJS.Editor;
using UnityEngine;

namespace OneJS.Tests.Editor {
    /// <summary>
    /// ProjectSetup.Verify is how an agent with no display sees its app. A 3 Dec cold agent set
    /// OneJS up correctly and closed with "Not checked: I haven't seen the UI render. There's no
    /// display." These cover what Verify says when it cannot run an app, which must be a reason
    /// and a failure, never an empty pass.
    /// </summary>
    public class ProjectVerifyTests {
        [Test]
        public void SizeDefaultsTo720p() {
            Assert.AreEqual((1280, 720), ProjectSetup.ParseSize(null));
            Assert.AreEqual((800, 600), ProjectSetup.ParseSize("800x600"));
        }

        [Test]
        public void ABadSizeSaysWhatItTakes() {
            var e = Assert.Throws<ArgumentException>(() => ProjectSetup.ParseSize("big"));
            StringAssert.Contains("WIDTHxHEIGHT", e.Message);
        }

        [Test]
        public void ARunnerWithNoPanelSettingsFailsWithAReason() {
            var go = new GameObject("VerifyNoPanel");
            go.SetActive(false);
            try {
                var runner = go.AddComponent<JSRunner>();
                var r = ProjectSetup.VerifyRunner(runner, "Assets/None.unity", Path.GetTempPath(), 64, 64, null);
                Assert.IsFalse(r.Passed);
                Assert.IsNotNull(r.Problem);
                StringAssert.Contains("FAILED", ProjectSetup.VerifySummary(r));
            } finally {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void AnErrorFailsARunThatRendered() {
            var r = new ProjectSetup.VerifyResult { Runner = "App", Scene = "Assets/Main.unity", Elements = 3 };
            Assert.IsTrue(r.Passed);
            r.Errors.Add("ReferenceError: foo is not defined");
            Assert.IsFalse(r.Passed);
            StringAssert.Contains("error: ReferenceError", ProjectSetup.VerifySummary(r));
        }

        [Test]
        public void NoPictureSaysWhy() {
            // Under -nographics the null device draws nothing, and a blank picture of a working app
            // reads as a broken one. The run reports why there is no picture instead.
            var r = new ProjectSetup.VerifyResult { Runner = "App", Scene = "S", Elements = 1, PictureNote = ProjectSetup.NoGraphicsNote };
            Assert.IsTrue(r.Passed);
            StringAssert.Contains("-nographics", ProjectSetup.VerifySummary(r));
            StringAssert.Contains("\"pictureNote\":\"no picture", ProjectSetup.VerifyJson(new List<ProjectSetup.VerifyResult> { r }));
        }

        [Test]
        public void TheReportIsJson() {
            var r = new ProjectSetup.VerifyResult { Runner = "A\"pp", Scene = "S", Elements = 1 };
            r.Texts.Add("line\none");
            var json = ProjectSetup.VerifyJson(new List<ProjectSetup.VerifyResult> { r });
            StringAssert.Contains("\"runner\":\"A\\\"pp\"", json);
            StringAssert.Contains("\"texts\":[\"line\\none\"]", json);
            StringAssert.Contains("\"passed\":true", json);
        }
    }
}
