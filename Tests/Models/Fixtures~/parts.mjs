// The Models tests' parts fixture (parts.glb): many skinned parts on one skeleton, as a
// character dressed in separate meshes is. The skeleton is 128 joints: `root`, `arm` above it,
// and 126 more that nothing hangs on. 40 one-box parts, alternately on `root` and on `arm`, list
// its joints three ways, a skin each: all 128, just `arm` and `root` in that order, and just
// `root` and `arm`. One more part, `aside`, lists all 128 from under a node 3 units to the side,
// which skinning ignores. One one-second clip, `Reach`, carries `arm` 4 units to the side. For
// the tests of how much of the joint palette an actor takes (GpuSkinPlayModeTests). Ours, so it
// carries no licence. No packages needed:
//     node parts.mjs
import fs from "node:fs"
import path from "node:path"

const JOINTS = 128, PARTS = 40
// Each skin's joints, and where `root` and `arm` are in it.
const SKINS = [Array.from({ length: JOINTS }, (_, j) => j), [1, 0], [0, 1]]
const chunks = [], views = [], accessors = []
let length = 0
function accessor(data, type, componentType, extra = {}) {
    const bytes = Buffer.from(data.buffer, data.byteOffset, data.byteLength)
    const pad = (4 - bytes.length % 4) % 4
    views.push({ buffer: 0, byteOffset: length, byteLength: bytes.length })
    chunks.push(bytes, Buffer.alloc(pad))
    length += bytes.length + pad
    const per = { SCALAR: 1, VEC3: 3, VEC4: 4, MAT4: 16 }[type]
    accessors.push({ bufferView: views.length - 1, componentType, count: data.length / per, type, ...extra })
    return accessors.length - 1
}
const FLOAT = 5126

// A box 0.4 units across with its foot at (x, y, z), every vertex on `joint`.
function box(x, y, z, joint) {
    const positions = [], normals = [], joints = [], weights = [], indices = []
    const h = 0.2
    for (let c = 0; c < 8; c++) {
        const p = [x + (c & 1 ? h : -h), y + (c & 2 ? 2 * h : 0), z + (c & 4 ? h : -h)]
        positions.push(...p)
        const n = [p[0] - x, p[1] - y - h, p[2] - z], l = Math.hypot(...n)
        normals.push(n[0] / l, n[1] / l, n[2] / l)
        joints.push(joint, 0, 0, 0)
        weights.push(1, 0, 0, 0)
    }
    for (const f of [[0, 2, 3, 1], [4, 5, 7, 6], [0, 1, 5, 4], [2, 6, 7, 3], [0, 4, 6, 2], [1, 3, 7, 5]]) {
        indices.push(f[0], f[1], f[2], f[0], f[2], f[3])
    }
    const lo = [x - h, y, z - h], hi = [x + h, y + 2 * h, z + h]
    return {
        primitives: [{
            attributes: {
                POSITION: accessor(new Float32Array(positions), "VEC3", FLOAT, { min: lo, max: hi }),
                NORMAL: accessor(new Float32Array(normals), "VEC3", FLOAT),
                JOINTS_0: accessor(new Uint8Array(joints), "VEC4", 5121),
                WEIGHTS_0: accessor(new Float32Array(weights), "VEC4", FLOAT),
            },
            indices: accessor(new Uint16Array(indices), "SCALAR", 5123),
            material: 0,
        }],
    }
}

// Parts on `root` stand on the ground in a 5 by 4 grid; parts on `arm` sit a unit higher.
const meshes = [], partNodes = []
for (let k = 0; k <= PARTS; k++) {
    const onArm = k % 2 === 1, skin = k < PARTS ? k % 3 : 0
    const x = ((k >> 1) % 5 - 2) * 0.25, z = (((k >> 1) / 5 | 0) - 2) * 0.25
    meshes.push({ name: `part${k}`, ...box(x, onArm ? 1 : 0, z, SKINS[skin].indexOf(onArm ? 1 : 0)) })
    partNodes.push({ name: k < PARTS ? `part${k}` : "aside", mesh: k, skin })
}

const skins = SKINS.map((joints) => {
    const inverse = new Float32Array(joints.length * 16)
    joints.forEach((j, at) => inverse.set([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, j === 1 ? -1 : 0, 0, 1], at * 16))
    return { joints, inverseBindMatrices: accessor(inverse, "MAT4", FLOAT), skeleton: 0 }
})
const KEYS = 11
const times = Float32Array.from({ length: KEYS }, (_, k) => k / (KEYS - 1))
const reach = new Float32Array(KEYS * 3)
for (let k = 0; k < KEYS; k++) reach.set([4 * k / (KEYS - 1), 1, 0], k * 3)
const aTimes = accessor(times, "SCALAR", FLOAT, { min: [0], max: [1] })
const aReach = accessor(reach, "VEC3", FLOAT)

// Nodes: the joints first (root 0, arm 1, then the rest), then the parts, then what holds `aside`.
const jointNodes = [{ name: "root", children: Array.from({ length: JOINTS - 1 }, (_, j) => j + 1) }, { name: "arm", translation: [0, 1, 0] }]
for (let j = 2; j < JOINTS; j++) jointNodes.push({ name: `joint${j}` })
const aside = JOINTS + PARTS
const nodes = [...jointNodes, ...partNodes, { name: "holder", translation: [3, 0, 0], children: [aside] }]

const gltf = {
    asset: { version: "2.0", generator: "OneJS Tests/Models/Fixtures~/parts.mjs" },
    scene: 0,
    scenes: [{ nodes: [0, ...partNodes.map((_, k) => JOINTS + k).filter((k) => k !== aside), nodes.length - 1] }],
    nodes,
    skins,
    meshes,
    materials: [{ name: "parts", pbrMetallicRoughness: { baseColorFactor: [0.4, 0.6, 0.8, 1], metallicFactor: 0 } }],
    animations: [{ name: "Reach", samplers: [{ input: aTimes, output: aReach, interpolation: "LINEAR" }], channels: [{ sampler: 0, target: { node: 1, path: "translation" } }] }],
    accessors,
    bufferViews: views,
    buffers: [{ byteLength: length }],
}
const bin = Buffer.concat(chunks)
const head = (a, b, c) => { const h = Buffer.alloc(a === 0x46546c67 ? 12 : 8); h.writeUInt32LE(a, 0); h.writeUInt32LE(b, 4); if (c !== undefined) h.writeUInt32LE(c, 8); return h }
let json = Buffer.from(JSON.stringify(gltf))
json = Buffer.concat([json, Buffer.alloc((4 - json.length % 4) % 4, 0x20)])
fs.writeFileSync(path.join(import.meta.dirname, "parts.glb"), Buffer.concat([
    head(0x46546c67, 2, 12 + 8 + json.length + 8 + bin.length), head(json.length, 0x4e4f534a), json, head(bin.length, 0x004e4942), bin,
]))
