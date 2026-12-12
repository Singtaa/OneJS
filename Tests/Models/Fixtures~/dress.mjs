// The Models tests' dress fixture (dress.glb): one rig of two joints (`root`, and `arm` 1 unit
// up it), and five parts that a villager's look shows or hides, each a skinned mesh of its own
// with its own material, so a test of parts drawn as one renderer can tell them apart:
//     Body   two boxes, the lower on root and the upper on arm ("skin")
//     Hat    a box above the arm, with uvs no other part has ("felt")
//     Coat   two primitives, so two submeshes ("wool" on root, "lining" on arm)
//     Boots  a wide flat box on root ("leather")
//     Cape   a thin box behind the arm, bound through a second skin that lists the two joints
//            the other way round, with its inverse binds to match ("silk")
// `Reach` carries the arm 4 units to the side over a second, as reach.glb's does.
// No packages needed:
//     node dress.mjs
import fs from "node:fs"
import path from "node:path"

const chunks = [], views = [], accessors = []
let length = 0
function accessor(data, type, componentType, extra = {}) {
    const bytes = Buffer.from(data.buffer, data.byteOffset, data.byteLength)
    const pad = (4 - bytes.length % 4) % 4
    views.push({ buffer: 0, byteOffset: length, byteLength: bytes.length })
    chunks.push(bytes, Buffer.alloc(pad))
    length += bytes.length + pad
    const per = { SCALAR: 1, VEC2: 2, VEC3: 3, VEC4: 4, MAT4: 16 }[type]
    accessors.push({ bufferView: views.length - 1, componentType, count: data.length / per, type, ...extra })
    return accessors.length - 1
}
const FLOAT = 5126

// A primitive of boxes, each [half width, bottom, top, z centre, joint], with uvs when asked.
function primitive(boxes, material, uvs = false) {
    const positions = [], normals = [], joints = [], weights = [], indices = [], uv = []
    for (const [half, y0, y1, z0, joint] of boxes) {
        const base = positions.length / 3
        for (let c = 0; c < 8; c++) {
            const p = [c & 1 ? half : -half, c & 2 ? y1 : y0, z0 + (c & 4 ? half : -half)]
            positions.push(...p)
            const n = [p[0], p[1] - (y0 + y1) / 2, p[2] - z0], l = Math.hypot(...n)
            normals.push(n[0] / l, n[1] / l, n[2] / l)
            joints.push(joint, 0, 0, 0)
            weights.push(1, 0, 0, 0)
            uv.push(c & 1 ? 1 : 0, c & 2 ? 1 : 0)
        }
        for (const f of [[0, 2, 3, 1], [4, 5, 7, 6], [0, 1, 5, 4], [2, 6, 7, 3], [0, 4, 6, 2], [1, 3, 7, 5]]) {
            indices.push(base + f[0], base + f[1], base + f[2], base + f[0], base + f[2], base + f[3])
        }
    }
    const min = [0, 1, 2].map((k) => Math.min(...positions.filter((_, i) => i % 3 === k)))
    const max = [0, 1, 2].map((k) => Math.max(...positions.filter((_, i) => i % 3 === k)))
    const attributes = {
        POSITION: accessor(new Float32Array(positions), "VEC3", FLOAT, { min, max }),
        NORMAL: accessor(new Float32Array(normals), "VEC3", FLOAT),
        JOINTS_0: accessor(new Uint8Array(joints), "VEC4", 5121),
        WEIGHTS_0: accessor(new Float32Array(weights), "VEC4", FLOAT),
    }
    if (uvs) attributes.TEXCOORD_0 = accessor(new Float32Array(uv), "VEC2", FLOAT)
    return { attributes, indices: accessor(new Uint16Array(indices), "SCALAR", 5123), material }
}

const meshes = [
    { name: "body", primitives: [primitive([[0.25, 0, 1, 0, 0], [0.25, 1, 2, 0, 1]], 0)] },
    { name: "hat", primitives: [primitive([[0.2, 2, 2.4, 0, 1]], 1, true)] },
    { name: "coat", primitives: [primitive([[0.3, 0.3, 1, 0, 0]], 2), primitive([[0.3, 1, 1.8, 0, 1]], 3)] },
    { name: "boots", primitives: [primitive([[0.35, 0, 0.2, 0.05, 0]], 4)] },
    // Joint 0 of the second skin is the arm.
    { name: "cape", primitives: [primitive([[0.05, 1, 2, -0.35, 0]], 5)] },
]

const identity = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]
const down = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, -1, 0, 1]
const rootThenArm = accessor(new Float32Array([...identity, ...down]), "MAT4", FLOAT)
const armThenRoot = accessor(new Float32Array([...down, ...identity]), "MAT4", FLOAT)

const KEYS = 11
const times = Float32Array.from({ length: KEYS }, (_, k) => k / (KEYS - 1))
const reach = new Float32Array(KEYS * 3)
for (let k = 0; k < KEYS; k++) reach.set([4 * k / (KEYS - 1), 1, 0], k * 3)
const aTimes = accessor(times, "SCALAR", FLOAT, { min: [0], max: [1] })
const aReach = accessor(reach, "VEC3", FLOAT)

const parts = ["Body", "Hat", "Coat", "Boots", "Cape"]
const gltf = {
    asset: { version: "2.0", generator: "OneJS Tests/Models/Fixtures~/dress.mjs" },
    scene: 0,
    scenes: [{ nodes: [0, ...parts.map((_, i) => 2 + i)] }],
    nodes: [
        { name: "root", children: [1] },
        { name: "arm", translation: [0, 1, 0] },
        ...parts.map((name, i) => ({ name, mesh: i, skin: name === "Cape" ? 1 : 0 })),
    ],
    skins: [
        { joints: [0, 1], inverseBindMatrices: rootThenArm, skeleton: 0 },
        { joints: [1, 0], inverseBindMatrices: armThenRoot, skeleton: 0 },
    ],
    meshes,
    materials: ["skin", "felt", "wool", "lining", "leather", "silk"].map((name, i) => ({
        name, pbrMetallicRoughness: { baseColorFactor: [0.3 + 0.1 * i, 0.5, 0.8 - 0.1 * i, 1], metallicFactor: 0 },
    })),
    animations: [
        { name: "Reach", samplers: [{ input: aTimes, output: aReach, interpolation: "LINEAR" }], channels: [{ sampler: 0, target: { node: 1, path: "translation" } }] },
    ],
    accessors,
    bufferViews: views,
    buffers: [{ byteLength: length }],
}
const bin = Buffer.concat(chunks)
const head = (a, b, c) => { const h = Buffer.alloc(a === 0x46546c67 ? 12 : 8); h.writeUInt32LE(a, 0); h.writeUInt32LE(b, 4); if (c !== undefined) h.writeUInt32LE(c, 8); return h }
let json = Buffer.from(JSON.stringify(gltf))
json = Buffer.concat([json, Buffer.alloc((4 - json.length % 4) % 4, 0x20)])
fs.writeFileSync(path.join(import.meta.dirname, "dress.glb"), Buffer.concat([
    head(0x46546c67, 2, 12 + 8 + json.length + 8 + bin.length), head(json.length, 0x4e4f534a), json, head(bin.length, 0x004e4942), bin,
]))
