// node --test "Tests/WebGL~/slweb-batches.test.mjs"
//
// Runs OneJSSLWeb.jslib's WebGPU half in node on a stand-in device that keeps the order the card would run things
// in: a pass counts when the encoder it was recorded into is submitted, a buffer write at once. A program has to
// run after what Unity recorded before it in the same frame, and never cost Unity its batch.
import { test, beforeEach } from "node:test"
import assert from "node:assert/strict"
import fs from "node:fs"

const source = fs.readFileSync(new URL("../../Plugins/WebGL/OneJSSLWeb.jslib", import.meta.url), "utf8")

globalThis.GPUTexture = class { constructor(name) { this.name = name; this.format = "rgba8unorm"; this.destroyed = false } createView() { return { of: this } } destroy() { this.destroyed = true } }
globalThis.GPUBufferUsage = { UNIFORM: 1, COPY_DST: 2 }

let OJSL, dev, ran, lost, scopes, uncaught, Release, buffers

function device() {
    const encoder = () => {
        const passes = []
        return {
            beginRenderPass({ colorAttachments: [a] }) {
                const pass = { into: a.view.of, reads: [], buf: null, bad: false }
                passes.push(pass)
                return { setPipeline() {}, setBindGroup(_, g) { pass.buf = g.buf; pass.reads = g.reads; pass.bad = g.bad }, draw() {}, end() {} }
            },
            beginComputePass() { return { end() {} } },
            finish() {
                if (passes.some((p) => p.bad)) scopes.length ? (scopes.at(-1).message = "bad pass") : uncaught.push("bad pass")
                return { passes }
            },
        }
    }
    return {
        queue: {
            writeBuffer(b, _, d) { b.data = d[2] },
            submit(list) {
                for (const { passes } of list) {
                    if (passes.some((p) => p.bad || p.into.destroyed || p.buf?.destroyed || p.reads.some((t) => t.destroyed))) { lost++; continue }
                    for (const p of passes) {
                        p.into.holds = { by: p.buf ? p.buf.data : "unity", saw: p.reads.map((t) => t.holds?.by) }
                        ran.push(p.into.name)
                    }
                }
            },
        },
        createCommandEncoder: encoder,
        createShaderModule: () => ({ getCompilationInfo: () => Promise.resolve({ messages: [] }) }),
        createRenderPipelineAsync: () => Promise.resolve({ getBindGroupLayout() {} }),
        createBuffer() { const b = { destroyed: false, destroy() { this.destroyed = true } }; buffers.push(b); return b },
        createSampler: () => ({}),
        createBindGroup({ entries }) {
            const reads = entries.filter((e) => e.resource.of).map((e) => e.resource.of)
            return { buf: entries[0].resource.buffer, reads, bad: reads.some((t) => t.bad) }
        },
        pushErrorScope() { scopes.push({ message: "" }) },
        popErrorScope() { const s = scopes.pop(); return Promise.resolve(s.message ? s : null) },
    }
}

const settle = () => new Promise((r) => setImmediate(r))
const WGSL = "var sl_tex0 : texture_2d<f32>;\nvar sl_samp0 : sampler;"
let nextId
const texture = (name) => { const t = new GPUTexture(name); t.id = nextId++; globalThis.wgpu[t.id] = t; return t }
/** A program that reads one texture, compiled and with its pipeline built. */
async function program(target) {
    const p = { id: OJSL.next++, failed: null }
    p.gpu = OJSL.gpuCompile(dev, p, WGSL)
    OJSL.programs[p.id] = p
    await settle()
    draw(p, target, target, 0)
    await settle()
    return p
}
/** Draws `p` into `into`, reading `reads`, at the time `secs`, which is what the picture then says it was drawn by. */
const draw = (p, into, reads, secs) => OJSL.gpuDraw(dev, p, into.id, 8, 8, secs, 1, new Float32Array(OJSL.uniformFloats), [[reads.id, 1, 1, 1, 0]], 0, 0, 0)
/** A frame of Unity's: it draws the scene, `then` runs, it draws the screen, and submits it all at the end. */
function unityFrame(scene, stamp, then) {
    const enc = dev.createCommandEncoder()
    const p = enc.beginRenderPass({ colorAttachments: [{ view: { of: scene } }] })
    p.setBindGroup(0, { buf: { data: stamp }, reads: [], bad: false })
    p.end()
    const said = then?.()
    dev.queue.submit([enc.finish()])
    return said
}

beforeEach(() => {
    const lib = {}
    new Function("mergeInto", "LibraryManager", source)((_, l) => Object.assign(lib, l), { library: {} })
    OJSL = globalThis.OJSL = lib.$OJSL
    Release = lib.OneJS_SLWeb_Release
    globalThis.wgpu = {}
    ran = []; lost = 0; scopes = []; uncaught = []; buffers = []; nextId = 1
    dev = device()
})

test("a program reading Unity's scene sees the scene of its own frame", async () => {
    const scene = texture("scene"), out = texture("out"), p = await program(out)
    unityFrame(scene, 1, () => draw(p, out, scene, 10))
    await settle()
    for (const n of [2, 3, 4]) {
        assert.equal(unityFrame(scene, n, () => draw(p, out, scene, n * 10)), 1)
        assert.deepEqual(out.holds, { by: n * 10, saw: [n] })
    }
    assert.equal(lost, 0)
})

test("one program drawn twice in a frame keeps each draw's own uniforms", async () => {
    const scene = texture("scene"), a = texture("a"), b = texture("b"), p = await program(a)
    unityFrame(scene, 1, () => { draw(p, a, scene, 1); draw(p, b, scene, 2) })
    await settle()
    for (let n = 0; n < 5; n++) unityFrame(scene, 2, () => { draw(p, a, scene, 0.25); draw(p, b, scene, 0.5) })
    assert.deepEqual([a.holds.by, b.holds.by], [0.25, 0.5])
    assert.ok(buffers.length <= 2, `${buffers.length} uniform buffers after five frames`)
})

test("a program reading another's new picture sees it, though its own set of textures is new", async () => {
    const scene = texture("scene"), first = texture("first"), second = texture("second")
    const p = await program(first), q = await program(texture("spare"))
    unityFrame(scene, 1, () => draw(p, first, scene, 1))
    await settle()
    unityFrame(scene, 2, () => { draw(p, first, scene, 7); draw(q, second, first, 8) })
    assert.deepEqual(second.holds, { by: 8, saw: [7] })
})

test("a set of textures that does not validate costs Unity nothing and stops the program", async () => {
    const scene = texture("scene"), bad = texture("bad"), out = texture("out"), p = await program(out)
    bad.bad = true
    unityFrame(scene, 1, () => draw(p, out, bad, 1))
    assert.equal(scene.holds.by, 1, "Unity's batch was drawn")
    await settle()
    assert.match(p.failed, /bad pass/)
    assert.deepEqual(uncaught, [])
})

test("a texture or program let go in the frame that drew it is destroyed once the batch is sent", async () => {
    const scene = texture("scene"), out = texture("out"), p = await program(out)
    unityFrame(scene, 1, () => draw(p, out, scene, 1))
    await settle()
    unityFrame(scene, 2, () => { draw(p, out, scene, 2); out.destroy(); Release(p.id); assert.equal(out.destroyed, false) })
    assert.equal(lost, 0)
    assert.equal(scene.holds.by, 2)
    assert.ok(out.destroyed && buffers.every((b) => b.destroyed))
})

test("with no batch of Unity's open, or a pass open in it, a program is drawn at once", async () => {
    const scene = texture("scene"), out = texture("out"), p = await program(out)
    draw(p, out, scene, 1)
    await settle()
    draw(p, out, scene, 2)
    assert.equal(out.holds.by, 2)
    const enc = dev.createCommandEncoder(), pass = enc.beginRenderPass({ colorAttachments: [{ view: { of: scene } }] })
    draw(p, out, scene, 3)
    assert.equal(out.holds.by, 3)
    pass.end()
})
