using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using NUnit.Framework;
using OneJS.GPU;
using OneJS.Models;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace OneJS.Tests.Models {
    /// <summary>
    /// Joints turned on top of a clip (ModelBridge.JointTurns.cs): in the actor's own frame, over
    /// the clip's pose, parents first, for one frame, never piling up on a joint no clip writes;
    /// read back without the turns; and followed by a skin on the graphics card and by what hangs
    /// on the joint. The fixture is reach.glb: `arm` stands on `root`, `Turn` holds the arm's
    /// rotation and `Reach` only its place, so under Reach nothing but the bridge puts it back.
    /// </summary>
    public class JointTurnsPlayModeTests {
        const int RootJoint = 0, Arm = 1;
        static readonly Quaternion Bend = Quaternion.AngleAxis(40, new Vector3(0.6f, 0, 0.8f));
        static readonly Quaternion Lean = Quaternion.AngleAxis(25, new Vector3(0, 0.8f, 0.6f));

        RenderTexture _screen;

        [SetUp]
        public void OnTheCpu() => ModelBridge.GpuSkinning = false;

        [TearDown]
        public void Clean() {
            ModelBridge.DisposeAll();
            ModelBridge.GpuSkinning = false;
            if (_screen != null) Object.Destroy(_screen);
            _screen = null;
        }

        static IEnumerator Load(Action<int> done, [CallerFilePath] string here = "") {
            Task<int> task = ModelBridge.Load(Path.Combine(Path.GetDirectoryName(here), "Fixtures~", "reach.glb"));
            while (!task.IsCompleted) yield return null;
            Assert.That(task.Exception, Is.Null);
            Assert.That(ModelBridge.Joints(task.Result), Is.EqualTo("root\narm"), "the fixture's joints, which the numbers here name");
            done(task.Result);
        }

        void Screen() {
            ModelBridge.SetCamera(0, 1, -10, 0, 1, 0, 60);
            ModelBridge.SetSun(false, 0, -1, 1, 1, 1, 1, 1, false);
            _screen = new RenderTexture(320, 180, 24);
            ModelBridge.SceneCamera.targetTexture = _screen;
        }

        static float[] Turn(int actor, int joint, Quaternion q) => new[] { actor, joint, q.x, q.y, q.z, q.w };

        // Frames with the turns asked for in each. After it the joints stand as the last one posed them.
        static IEnumerator Frames(int frames, params float[][] turns) {
            for (int i = 0; i < frames; i++) {
                foreach (var turn in turns) ModelBridge.TurnJoints(turn);
                yield return null;
                ModelBridge.SceneCamera.Render();
            }
        }

        static Transform Joint(int actor, string name) =>
            ModelBridge.ActorObject(actor).GetComponentsInChildren<Transform>(true).First(t => t.name == name);

        // How a joint faces in its actor's own frame.
        static Quaternion Faces(int actor, string joint) =>
            Quaternion.Inverse(ModelBridge.ActorObject(actor).transform.rotation) * Joint(actor, joint).rotation;

        static void Same(Quaternion found, Quaternion wanted, string what) =>
            Assert.That(Quaternion.Angle(found, wanted), Is.LessThan(0.1f), $"{what}: {found.eulerAngles}, not {wanted.eulerAngles}");

        static bool Working => Resources.FindObjectsOfTypeAll<JointTurner>().Any(t => t.enabled);

        // An actor turned and scaled in the world, its clip held at `at` seconds.
        static int Held(int model, string clip, float at) {
            int actor = ModelBridge.Spawn(model, 0, 0, 0, 70, 1.5f, false, false);
            Assert.That(ModelBridge.Play(actor, clip, true, 0), Is.True);
            ModelBridge.SetSpeed(actor, 0);
            ModelBridge.ActorObject(actor).GetComponentInChildren<Animation>(true)[clip].time = at;
            return actor;
        }

        [UnityTest]
        public IEnumerator ATurn_IsInTheActorsFrame_OverTheClipsPose_AndHoldsOneFrame() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            int actor = Held(model, "Turn", 0.5f);
            yield return Frames(3);
            Assert.That(Working, Is.False, "nothing was turned, and yet something runs");
            var clip = Faces(actor, "arm");
            Assert.That(Quaternion.Angle(clip, Faces(actor, "root")), Is.GreaterThan(20), "the clip has not turned the arm, so there is nothing to turn on top of");

            yield return Frames(5, Turn(actor, Arm, Bend));
            Same(Faces(actor, "arm"), Bend * clip, "the arm after five frames of the same turn");
            yield return Frames(1);
            Same(Faces(actor, "arm"), clip, "the arm a frame after its last turn");
            yield return Frames(1);
            Assert.That(Working, Is.False, "nothing is turned any more, and yet something runs");
        }

        [UnityTest]
        public IEnumerator AJointItsClipDoesNotTurn_GoesBack_AndItsTurnsDoNotPileUp() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            int actor = ModelBridge.Spawn(model, 0, 0, 0, 70, 1, false, false);
            Assert.That(ModelBridge.Play(actor, "Reach", true, 0), Is.True);
            yield return Frames(3);
            var clip = Faces(actor, "arm");
            yield return Frames(6, Turn(actor, Arm, Bend));
            Same(Faces(actor, "arm"), Bend * clip, "six frames of one turn");
            yield return Frames(2, Turn(actor, Arm, Lean));
            Same(Faces(actor, "arm"), Lean * clip, "another turn after it");
            yield return Frames(2);
            Same(Faces(actor, "arm"), clip, "none");
        }

        [UnityTest]
        public IEnumerator Parents_TurnBeforeWhatHangsOnThem_AndTheLastTurnOfAJointWins() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            int actor = Held(model, "Turn", 0.5f);
            yield return Frames(3);
            var arm = Faces(actor, "arm");
            var root = Faces(actor, "root");
            // The child is asked for first, in a call of its own, and once wrongly.
            yield return Frames(3, Turn(actor, Arm, Quaternion.AngleAxis(90, Vector3.up)), Turn(actor, Arm, Bend), Turn(actor, RootJoint, Lean));
            Same(Faces(actor, "root"), Lean * root, "the parent");
            Same(Faces(actor, "arm"), Bend * (Lean * arm), "the child, carried and then turned");
            // Only the parent: the child is carried.
            yield return Frames(2, Turn(actor, RootJoint, Lean));
            Same(Faces(actor, "arm"), Lean * arm, "the child, carried");
        }

        [UnityTest]
        public IEnumerator ReadJoints_GivesTheClipsPose_WithoutTheTurns() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            int actor = Held(model, "Reach", 0.5f);
            yield return Frames(3);
            var go = ModelBridge.ActorObject(actor).transform;
            var clip = Faces(actor, "arm");
            var place = Quaternion.Inverse(go.rotation) * (Joint(actor, "arm").position - go.position);
            Assert.That(place.magnitude, Is.GreaterThan(3), "the clip has not moved the arm");
            for (int i = 0; i < 3; i++) {
                yield return Frames(1, Turn(actor, Arm, Bend), Turn(actor, RootJoint, Lean));
                Same(Faces(actor, "root"), Lean, "the root as it is drawn");
                var read = BufferBits.Parse(ModelBridge.ReadJoints(new float[] { actor, Arm, actor, 99, -5, 0 }));
                Assert.That(read.Length, Is.EqualTo(21));
                Assert.That((new Vector3(read[0], read[1], read[2]) - place).magnitude, Is.LessThan(1e-3f), "its place");
                Same(new Quaternion(read[3], read[4], read[5], read[6]), clip, "its rotation");
                Assert.That(read.Skip(7).All(f => f == 0), Is.True, "no such joint, and no such actor, read as something");
            }
        }

        [UnityTest]
        public IEnumerator TurnsOfNothing_AreSkipped() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            ModelBridge.TurnJoints(new float[0]);
            ModelBridge.TurnJoints(null);
            int actor = Held(model, "Turn", 0.5f);
            yield return Frames(3);
            var clip = Faces(actor, "arm");
            yield return Frames(2, Turn(actor + 50, Arm, Bend), Turn(actor, 2, Bend), Turn(actor, -1, Bend),
                Turn(actor, Arm, new Quaternion(0, 0, 0, 0)), Turn(actor, Arm, new Quaternion(float.NaN, 0, 0, 1)));
            Same(Faces(actor, "arm"), clip, "the arm");
            // A quaternion of any length turns as the same one of length 1.
            yield return Frames(2, Turn(actor, Arm, new Quaternion(Bend.x * 3, Bend.y * 3, Bend.z * 3, Bend.w * 3)));
            Same(Faces(actor, "arm"), Bend * clip, "the arm by a long quaternion");
            // Destroyed between its turn and the frame's end.
            ModelBridge.TurnJoints(Turn(actor, Arm, Bend));
            ModelBridge.Destroy(actor);
            yield return Frames(2);
            Assert.That(Working, Is.False);
        }

        [UnityTest]
        public IEnumerator AnActorNobodySees_IsNotTurned_UntilItIsSeen() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            int actor = Held(model, "Reach", 0);
            // Not seen yet, and turned all the same: its first frame is drawn with its turns.
            yield return Frames(1, Turn(actor, Arm, Bend));
            Same(Faces(actor, "arm"), Bend, "the first frame's turn");
            yield return Frames(3, Turn(actor, Arm, Bend));
            ModelBridge.SetCamera(0, 1, -10, 0, 1, -20, 60);
            yield return Frames(3, Turn(actor, Arm, Bend));
            yield return Frames(3, Turn(actor, Arm, Lean));
            Same(Faces(actor, "arm"), Bend, "the arm behind the camera");
            ModelBridge.SetCamera(0, 1, -10, 0, 1, 0, 60);
            yield return Frames(3, Turn(actor, Arm, Lean));
            Same(Faces(actor, "arm"), Lean, "the arm seen again");
        }

        [UnityTest]
        public IEnumerator WhatHangsOnATurnedJoint_GoesWithIt() {
            int model = 0;
            yield return Load(m => model = m);
            Screen();
            int actor = Held(model, "Turn", 0.5f);
            int hat = ModelBridge.Spawn(model, 0, 0, 0, 0, 0.2f, false, false);
            Assert.That(ModelBridge.Attach(hat, actor, "arm", 0, 1, 0, 0, 0, 0, 0.2f), Is.EqualTo(""));
            yield return Frames(3);
            var before = ModelBridge.ActorObject(hat).transform.rotation;
            var facing = ModelBridge.ActorObject(actor).transform.rotation;
            yield return Frames(2, Turn(actor, Arm, Bend));
            Same(ModelBridge.ActorObject(hat).transform.rotation, facing * Bend * Quaternion.Inverse(facing) * before, "the hat");
        }

        // Which pixels differ from the corner's, the camera's clear colour.
        bool[] Covered() {
            var was = RenderTexture.active;
            RenderTexture.active = _screen;
            var read = new Texture2D(_screen.width, _screen.height, TextureFormat.RGBA32, false);
            read.ReadPixels(new Rect(0, 0, _screen.width, _screen.height), 0, 0);
            read.Apply();
            RenderTexture.active = was;
            var pixels = read.GetPixels32();
            Object.Destroy(read);
            var clear = pixels[0];
            return pixels.Select(p => Mathf.Abs(p.r - clear.r) + Mathf.Abs(p.g - clear.g) + Mathf.Abs(p.b - clear.b) > 12).ToArray();
        }

        static int Apart(bool[] a, bool[] b) => a.Where((covered, i) => covered != b[i]).Count();

        [UnityTest]
        public IEnumerator ASkinOnTheGraphicsCard_ShowsTheTurns_AndWritesOnlyWhatChanged() {
            if (GraphicsSettings.currentRenderPipeline == null) Assert.Ignore("the built-in pipeline keeps skins on the CPU");
            if (!SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat)) Assert.Ignore("no float textures: skins stay on the CPU");
            int model = 0;
            yield return Load(m => model = m);
            Screen();

            int cpu = Held(model, "Turn", 0.5f);
            yield return Frames(4);
            var unturned = Covered();
            yield return Frames(4, Turn(cpu, Arm, Bend));
            var onCpu = Covered();
            ModelBridge.Destroy(cpu);
            yield return Frames(1);

            ModelBridge.GpuSkinning = true;
            int gpu = Held(model, "Turn", 0.5f);
            Assert.That(ModelBridge.GpuSkinCount, Is.EqualTo(1));
            yield return Frames(4, Turn(gpu, Arm, Bend));
            var onGpu = Covered();
            int covered = onCpu.Count(c => c);
            Assert.That(covered, Is.GreaterThan(200), "nothing was drawn, so nothing was compared");
            Assert.That(Apart(unturned, onCpu), Is.GreaterThan(covered / 10), "the turn moves too little to be seen here");
            Assert.That(Apart(onGpu, onCpu), Is.LessThanOrEqualTo(covered / 50), "the graphics card's skin is not where the CPU's is");

            // The same turn on a clip that stands still poses nothing new, read back or not.
            int before = ModelBridge.PosesWritten;
            for (int i = 0; i < 5; i++) {
                ModelBridge.ReadJoints(new float[] { gpu, Arm });
                yield return Frames(1, Turn(gpu, Arm, Bend));
            }
            Assert.That(ModelBridge.PosesWritten - before, Is.EqualTo(0), "the same pose was written again");
            // Another turn is written, and so is the end of it.
            yield return Frames(2, Turn(gpu, Arm, Lean));
            Assert.That(ModelBridge.PosesWritten - before, Is.EqualTo(1), "another turn");
            yield return Frames(3);
            Assert.That(ModelBridge.PosesWritten - before, Is.EqualTo(2), "the turns' end");
            Assert.That(Apart(Covered(), unturned), Is.LessThanOrEqualTo(covered / 50), "without its turns it is not back where it stood");
            yield return Frames(3);
            Assert.That(ModelBridge.PosesWritten - before, Is.EqualTo(2), "an actor without turns costs a write");
        }
    }
}
