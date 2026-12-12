// The Models tests' twin hands fixture (twins.glb): a rig with two joints named `hand`, the
// first under `root` and the second under `elbow`, and three parts in this order, each bound
// through a skin of its own:
//     Head   on root alone, so it has no hand
//     Left   on root and the first hand
//     Right  on root, elbow and the second hand
// Attached by `hand`, an actor hangs on the first hand, the first the parts name in their order;
// merging Head and Right must not change that. No packages needed:
//     node twins.mjs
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
    const per = { SCALAR: 1, VEC3: 3, VEC4: 4, MAT4: 16 }[type]
    accessors.push({ bufferView: views.length - 1, componentType, count: data.length / per, type, ...extra })
    return accessors.length - 1
}
const FLOAT = 5126

// A box from (x - half, y0) to (x + half, y1), every vertex on one joint of its skin.
function box(x, half, y0, y1, joint, material) {
    const positions = [], normals = [], joints = [], weights = [], indices = []
    for (let c = 0; c < 8; c++) {
        const p = [x + (c & 1 ? half : -half), c & 2 ? y1 : y0, c & 4 ? half : -half]
        positions.push(...p)
        const n = [p[0] - x, p[1] - (y0 + y1) / 2, p[2]], l = Math.hypot(...n)
        normals.push(n[0] / l, n[1] / l, n[2] / l)
        joints.push(joint, 0, 0, 0)
        weights.push(1, 0, 0, 0)
    }
    for (const f of [[0, 2, 3, 1], [4, 5, 7, 6], [0, 1, 5, 4], [2, 6, 7, 3], [0, 4, 6, 2], [1, 3, 7, 5]]) {
        indices.push(f[0], f[1], f[2], f[0], f[2], f[3])
    }
    const min = [0, 1, 2].map((k) => Math.min(...positions.filter((_, i) => i % 3 === k)))
    const max = [0, 1, 2].map((k) => Math.max(...positions.filter((_, i) => i % 3 === k)))
    return {
        attributes: {
            POSITION: accessor(new Float32Array(positions), "VEC3", FLOAT, { min, max }),
            NORMAL: accessor(new Float32Array(normals), "VEC3", FLOAT),
            JOINTS_0: accessor(new Uint8Array(joints), "VEC4", 5121),
            WEIGHTS_0: accessor(new Float32Array(weights), "VEC4", FLOAT),
        },
        indices: accessor(new Uint16Array(indices), "SCALAR", 5123),
        material,
    }
}

const at = (x, y) => [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, -x, -y, 0, 1]
const gltf = {
    asset: { version: "2.0", generator: "OneJS Tests/Models/Fixtures~/twins.mjs" },
    scene: 0,
    scenes: [{ nodes: [0, 4, 5, 6] }],
    nodes: [
        { name: "root", children: [1, 2] },
        { name: "hand", translation: [1, 1, 0] },
        { name: "elbow", translation: [-1, 1, 0], children: [3] },
        { name: "hand", translation: [0, 0.5, 0] },
        { name: "Head", mesh: 0, skin: 0 },
        { name: "Left", mesh: 1, skin: 1 },
        { name: "Right", mesh: 2, skin: 2 },
    ],
    skins: [
        { joints: [0], inverseBindMatrices: accessor(new Float32Array(at(0, 0)), "MAT4", FLOAT), skeleton: 0 },
        { joints: [0, 1], inverseBindMatrices: accessor(new Float32Array([...at(0, 0), ...at(1, 1)]), "MAT4", FLOAT), skeleton: 0 },
        { joints: [0, 2, 3], inverseBindMatrices: accessor(new Float32Array([...at(0, 0), ...at(-1, 1), ...at(-1, 1.5)]), "MAT4", FLOAT), skeleton: 0 },
    ],
    meshes: [
        { name: "head", primitives: [box(0, 0.2, 1.6, 2, 0, 0)] },
        { name: "left", primitives: [box(1, 0.15, 0.8, 1.2, 1, 1)] },
        { name: "right", primitives: [box(-1, 0.15, 1.3, 1.7, 2, 2)] },
    ],
    materials: ["head", "left", "right"].map((name, i) => ({
        name, pbrMetallicRoughness: { baseColorFactor: [0.3 + 0.2 * i, 0.5, 0.8 - 0.2 * i, 1], metallicFactor: 0 },
    })),
    accessors,
    bufferViews: views,
    buffers: [{ byteLength: length }],
}
const bin = Buffer.concat(chunks)
const head = (a, b, c) => { const h = Buffer.alloc(a === 0x46546c67 ? 12 : 8); h.writeUInt32LE(a, 0); h.writeUInt32LE(b, 4); if (c !== undefined) h.writeUInt32LE(c, 8); return h }
let json = Buffer.from(JSON.stringify(gltf))
json = Buffer.concat([json, Buffer.alloc((4 - json.length % 4) % 4, 0x20)])
fs.writeFileSync(path.join(import.meta.dirname, "twins.glb"), Buffer.concat([
    head(0x46546c67, 2, 12 + 8 + json.length + 8 + bin.length), head(json.length, 0x4e4f534a), json, head(bin.length, 0x004e4942), bin,
]))
