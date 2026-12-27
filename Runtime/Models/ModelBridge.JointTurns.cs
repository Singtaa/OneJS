using System.Collections.Generic;
using OneJS.GPU;
using UnityEngine;

namespace OneJS.Models {
    // Turning an actor's joints on top of its clip: a cape that swings, a head that looks at
    // something. A turn is in the actor's own frame, about the joint's origin, over whatever pose
    // the clip gave that frame, and holds for one frame.
    //
    // It is made on the joints' Transforms, after the clips are sampled and before anything reads
    // them to draw, so a skin on the CPU, a skin on the graphics card and what hangs on a joint
    // all follow. Unity's Animation writes only the joints its clips hold, and none while the
    // actor is unseen or its clip has ended, so a turned joint keeps what it had before its turn:
    // a joint still as the turn left it was not written since, and goes back to that first. Turns
    // never pile up.
    //
    // Nothing here runs in a scene that turns no joint: the component that does is made at the
    // first turn, and is off while no actor carries one.
    public static partial class ModelBridge {
        /// <summary>
        /// A model's joints in the order <see cref="Joints"/> lists them: the skin and the place in
        /// its bones each is found at, the joint it hangs on directly (-1 for none listed), and how
        /// far it is from the root.
        /// </summary>
        internal sealed class JointList {
            public readonly List<string> names = new();
            public readonly List<int> skins = new();
            public readonly List<int> bones = new();
            public readonly List<int> parents = new();
            public readonly List<int> depths = new();
        }

        /// <summary>An actor's turned joints, all by the joint's place in <see cref="Joints"/>.</summary>
        internal sealed class JointTurns {
            public JointList list;
            public Transform[] joints;
            // The turn asked for, the joint's own rotation before its last turn and after it, and
            // the way it faces now in the actor's frame.
            public Quaternion[] turn, was, wrote, faces;
            public byte[] state;
            // Asked for the coming pose, parents first, and in the last one posed.
            public List<int> asked = new(), posed = new();
            // Whether the palette has yet to be written with what the turns came to.
            public bool changed;
            public bool everPosed, listed;
        }

        // A joint's state: asked for the coming pose, turned as its Transform stands, turned in
        // the last pose.
        const byte JointAsked = 1, JointTurned = 2, JointPosed = 4;

        // The layout of one turn of TurnJoints' array.
        struct JointTurn {
#pragma warning disable 0649
            public float actor, joint;
            public Quaternion turn;
#pragma warning restore 0649
        }

        // The actors asked for or carrying a turn.
        static readonly List<Actor> _turning = new();
        static JointTurner _turner;

        /// <summary>
        /// Turns joints on top of the pose their clips give the coming frame, for that frame only.
        /// Six floats a turn: the actor's id, the joint's place in <see cref="Joints"/>, and a
        /// quaternion (x, y, z, w) in the actor's own frame, about the joint's origin. Parents turn
        /// before what hangs on them, which is carried and then takes its own turn. Calls in a frame
        /// add up, the last one winning for a joint. A turn of no actor, of no joint or of no
        /// length is skipped, and so is an actor nobody sees.
        /// </summary>
        public static void TurnJoints(TypedArrayView turns) {
            if (turns == null || turns.Length < 6) return;
            foreach (var one in turns.As<JointTurn>()) {
                if (!_actors.TryGetValue((int)one.actor, out var a) || a.go == null) continue;
                var t = TurnsOf(a);
                int j = (int)one.joint;
                if (j < 0 || j >= t.joints.Length) continue;
                float length = Mathf.Sqrt(Quaternion.Dot(one.turn, one.turn));
                // Not a NaN either, which would take the joint and all on it off the screen.
                if (!(length > 1e-6f) || float.IsInfinity(length)) continue;
                t.turn[j] = new Quaternion(one.turn.x / length, one.turn.y / length, one.turn.z / length, one.turn.w / length);
                if ((t.state[j] & JointAsked) != 0) continue;
                t.state[j] |= JointAsked;
                int at = t.asked.Count;
                while (at > 0 && t.list.depths[t.asked[at - 1]] > t.list.depths[j]) at--;
                t.asked.Insert(at, j);
                if (t.listed) continue;
                t.listed = true;
                _turning.Add(a);
            }
            if (_turning.Count == 0) return;
            if (_turner == null) _turner = Root.gameObject.AddComponent<JointTurner>();
            _turner.enabled = true;
        }

        /// <summary>
        /// Where joints are and how they face as their clips have them, without the turns of
        /// <see cref="TurnJoints"/>: the pose of the last frame drawn, since the clips move after
        /// the caller. Two floats an ask, the actor's id and the joint's place in
        /// <see cref="Joints"/>. Seven an answer, x, y, z and a quaternion, with the actor's place
        /// and rotation taken off and its scale left in, so in metres; all zeros for no such actor
        /// or joint. As <see cref="BufferBits"/> text.
        /// </summary>
        public static string ReadJoints(TypedArrayView asks) {
            if (asks == null || asks.Length < 2) return "";
            var pairs = asks.As<Vector2>();
            var answer = new float[pairs.Length * 7];
            for (int i = 0, k = 0; i < pairs.Length; i++, k += 7) {
                if (!_actors.TryGetValue((int)pairs[i].x, out var a) || a.go == null) continue;
                var t = TurnsOf(a);
                int j = (int)pairs[i].y;
                if (j < 0 || j >= t.joints.Length) continue;
                foreach (int turned in t.posed) TakeOffTurn(t, turned);
                a.go.transform.GetPositionAndRotation(out var at, out var facing);
                t.joints[j].GetPositionAndRotation(out var p, out var q);
                var back = Quaternion.Inverse(facing);
                p = back * (p - at);
                q = back * q;
                answer[k] = p.x;
                answer[k + 1] = p.y;
                answer[k + 2] = p.z;
                answer[k + 3] = q.x;
                answer[k + 4] = q.y;
                answer[k + 5] = q.z;
                answer[k + 6] = q.w;
            }
            return BufferBits.Format(answer);
        }

        static JointList JointsOf(Model m) {
            if (m.jointList != null) return m.jointList;
            var list = new JointList();
            if (m.template == null) return list;
            var places = new Dictionary<Transform, int>();
            var known = new HashSet<string>();
            var joints = new List<Transform>();
            var skins = m.template.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int s = 0; s < skins.Length; s++) {
                var bones = skins[s].bones;
                for (int b = 0; b < bones.Length; b++) {
                    // A part lists the joints of the parts before it: only a new one is asked its name.
                    if (bones[b] == null || places.ContainsKey(bones[b]) || !known.Add(bones[b].name)) continue;
                    places[bones[b]] = joints.Count;
                    joints.Add(bones[b]);
                    list.names.Add(bones[b].name);
                    list.skins.Add(s);
                    list.bones.Add(b);
                }
            }
            foreach (var joint in joints) {
                list.parents.Add(joint.parent != null && places.TryGetValue(joint.parent, out int parent) ? parent : -1);
                int depth = 0;
                for (var up = joint.parent; up != null; up = up.parent) depth++;
                list.depths.Add(depth);
            }
            return m.jointList = list;
        }

        static JointTurns TurnsOf(Actor a) {
            if (a.turns != null) return a.turns;
            var list = _models.TryGetValue(a.model, out var m) ? JointsOf(m) : new JointList();
            int n = list.names.Count;
            var t = new JointTurns {
                list = list, joints = new Transform[n], state = new byte[n],
                turn = new Quaternion[n], was = new Quaternion[n], wrote = new Quaternion[n], faces = new Quaternion[n],
            };
            // An actor's skins are in its template's order, on the graphics card or not, and
            // `renderers` holds none of what is attached to it.
            var bones = new List<Transform[]>();
            if (a.gpuSkins != null) foreach (var skin in a.gpuSkins) bones.Add(skin.bones);
            else if (n > 0) foreach (var r in a.renderers) if (r is SkinnedMeshRenderer skin) bones.Add(skin.bones);
            for (int j = 0; j < n; j++) t.joints[j] = bones[list.skins[j]][list.bones[j]];
            return a.turns = t;
        }

        // Puts a joint back as it was before its turn, unless its clip has written it since.
        static void TakeOffTurn(JointTurns t, int j) {
            if ((t.state[j] & JointTurned) == 0) return;
            t.state[j] &= unchecked((byte)~JointTurned);
            if (t.joints[j].localRotation.Equals(t.wrote[j])) t.joints[j].localRotation = t.was[j];
        }

        // Once a frame, after the clips (JointTurner).
        internal static void PoseTurnedJoints() {
            for (int i = _turning.Count - 1; i >= 0; i--) {
                var a = _turning[i];
                if (a.go != null) PoseTurns(a, a.turns);
                if (a.go != null && a.turns.posed.Count > 0) continue;
                a.turns.listed = false;
                _turning[i] = _turning[_turning.Count - 1];
                _turning.RemoveAt(_turning.Count - 1);
            }
            if (_turning.Count == 0 && _turner != null) _turner.enabled = false;
        }

        static void PoseTurns(Actor a, JointTurns t) {
            // An unseen actor's clips stand still and nothing draws it, so it stays as it was last
            // posed. Its first turns are made all the same: one spawned this frame is not seen yet.
            if (t.everPosed && !Seen(a)) {
                foreach (int j in t.asked) t.state[j] &= unchecked((byte)~JointAsked);
                t.asked.Clear();
                return;
            }
            foreach (int j in t.posed) {
                if ((t.state[j] & JointAsked) != 0) continue;
                TakeOffTurn(t, j);
                t.state[j] = 0;
                t.changed = true;
            }
            if (t.asked.Count > 0) {
                t.everPosed = true;
                var back = Quaternion.Inverse(a.go.transform.rotation);
                foreach (int j in t.asked) {
                    var joint = t.joints[j];
                    var own = joint.localRotation;
                    if ((t.state[j] & JointTurned) != 0 && own.Equals(t.wrote[j])) own = t.was[j];
                    // How its parent faces in the actor's frame: known for a parent just turned,
                    // so a chain climbs to the root once.
                    int parent = t.list.parents[j];
                    var from = parent >= 0 && (t.state[parent] & JointAsked) != 0 ? t.faces[parent] : back * joint.parent.rotation;
                    t.faces[j] = t.turn[j] * (from * own);
                    joint.localRotation = Quaternion.Inverse(from) * t.faces[j];
                    var wrote = joint.localRotation;
                    if ((t.state[j] & JointPosed) == 0 || !wrote.Equals(t.wrote[j])) t.changed = true;
                    t.was[j] = own;
                    t.wrote[j] = wrote;
                }
                foreach (int j in t.asked) t.state[j] = JointTurned | JointPosed;
            }
            (t.posed, t.asked) = (t.asked, t.posed);
            t.asked.Clear();
        }

        // Whether an actor's turns changed its joints since its palette was last written.
        static bool TurnsChanged(Actor a) {
            if (a.turns == null || !a.turns.changed) return false;
            a.turns.changed = false;
            return true;
        }

        static void StopTurns() {
            _turning.Clear();
            _turner = null;
        }
    }

    /// <summary>
    /// Runs <see cref="ModelBridge.PoseTurnedJoints"/> after Unity has sampled the clips and
    /// after every other LateUpdate, before skinning and drawing. On the scene's root, and on only
    /// while an actor's joints are turned.
    /// </summary>
    [ExecuteAlways, DefaultExecutionOrder(32000), AddComponentMenu("")]
    sealed class JointTurner : MonoBehaviour {
        void LateUpdate() => ModelBridge.PoseTurnedJoints();
    }
}
