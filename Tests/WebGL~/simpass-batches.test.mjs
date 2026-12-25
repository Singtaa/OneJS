// node --test "Tests/WebGL~/simpass-batches.test.mjs"
//
// Runs OneJSSimPass.jslib on OneJSSLWeb.jslib in node, on a stand-in device that keeps the order the card would run
// things in: Unity's frame is one batch submitted at its end, and what the page submits itself runs before it. A sim
// pass has to draw over the scene of its own frame, leave Unity's batch whole, and never hide it from the programs.
import { test, beforeEach } from "node:test"
import assert from "node:assert/strict"
import fs from "node:fs"

const source = (name) => fs.readFileSync(new URL(`../../Plugins/WebGL/${name}.jslib`, import.meta.url), "utf8")

globalThis.GPUTexture = class { constructor(name) { this.name = name; this.format = "rgba16float"; this.destroyed = false } createView() { return { of: this } } destroy() { this.destroyed = true } }
globalThis.GPUBufferUsage = { UNIFORM: 1, COPY_DST: 2, STORAGE: 4, COPY_SRC: 8 }
globalThis.GPUShaderStage = { VERTEX: 1, FRAGMENT: 2, COMPUTE: 4 }
globalThis.UTF8ToString = (s) => s
globalThis.HEAPF32 = new Float32Array(64)

let OJSL, lib, dev, lost, scopes, uncaught, buffers, nextId

function device() {
    const usable = (r) => !r.destroyed
    return {
        queue: {
            writeBuffer(b, _, d) { b.data = Array.from(d) },
            submit(list) {
                for (const { passes } of list) {
                    if (passes.some((p) => p.bad || !p.uses.every(usable))) { lost++; continue }
                    for (const p of passes) p.run()
                }
            },
        },
        createCommandEncoder() {
            const passes = []
            return {
                beginRenderPass({ colorAttachments: [a] }) {
                    const into = a.view.of, pass = { uses: [into], bad: false, by: null, run() {} }
                    passes.push(pass)
                    return {
                        setPipeline() {},
                        setBindGroup(_, g) { pass.uses.push(...g.uses); pass.bad = g.bad; pass.by = g },
                        // The scene is cleared and drawn; a sim pass adds itself to what the picture holds.
                        draw() { const n = pass.by.uses[1]; pass.run = () => into.holds.push("sim " + n.steps) },
                        clearTo(stamp) { pass.run = () => { into.holds = [stamp] } },
                        end() {},
                    }
                },
                beginComputePass() {
                    const pass = { uses: [], bad: false, run() {} }
                    passes.push(pass)
                    return { setPipeline() {}, setBindGroup(_, g) { pass.uses.push(...g.uses) }, dispatchWorkgroups() { pass.run = () => { pass.uses[1].steps++ } }, end() {} }
                },
                clearBuffer() {},
                copyBufferToBuffer() {},
                finish() {
                    if (passes.some((p) => p.bad)) scopes.length ? (scopes.at(-1).message = "bad pass") : uncaught.push("bad pass")
                    return { passes }
                },
            }
        },
        createShaderModule: () => ({ getCompilationInfo: () => Promise.resolve({ messages: [] }) }),
        createRenderPipelineAsync: () => Promise.resolve({}),
        createComputePipelineAsync: () => Promise.resolve({}),
        createPipelineLayout: () => ({}),
        createBindGroupLayout: () => ({}),
        createBuffer({ label }) { const b = { label, steps: 0, destroyed: false, destroy() { this.destroyed = true }, mapAsync: () => new Promise(() => {}) }; buffers.push(b); return b },
        createBindGroup({ entries }) {
            const uses = entries.map((e) => e.resource.of ?? e.resource.buffer)
            return { uses, bad: uses.some((u) => u.bad) }
        },
        pushErrorScope() { scopes.push({ message: "" }) },
        popErrorScope() { const s = scopes.pop(); return Promise.resolve(s.message ? s : null) },
    }
}

const settle = () => new Promise((r) => setImmediate(r))
const texture = (name, format) => { const t = new GPUTexture(name); if (format) t.format = format; t.holds = []; t.id = nextId++; globalThis.wgpu[t.id] = t; return t }
const step = (id) => lib.OneJS_SimPass_Step(id, 0, 4, 1)
const draw = (id, scene, depth) => lib.OneJS_SimPass_Draw(id, scene.id, depth.id, 8, 8, 0, 100)
async function simPass() {
    const id = lib.OneJS_SimPass_Create("wgsl", 4, 32, 16)
    await settle()
    return id
}
/** A frame of Unity's: it draws the scene as `stamp`, `then` runs, and it submits it all at the end. */
function unityFrame(scene, stamp, then) {
    const enc = dev.createCommandEncoder()
    const p = enc.beginRenderPass({ colorAttachments: [{ view: { of: scene } }] })
    p.clearTo(stamp)
    p.end()
    const said = then?.(enc)
    dev.queue.submit([enc.finish()])
    return said
}

beforeEach(() => {
    lib = {}
    globalThis.wgpu = {}
    globalThis.Module = {}
    for (const name of ["OneJSSLWeb", "OneJSSimPass"]) new Function("mergeInto", "LibraryManager", source(name))((_, l) => Object.assign(lib, l), { library: {} })
    OJSL = globalThis.OJSL = lib.$OJSL
    globalThis.OJSIM = lib.$OJSIM
    lost = 0; scopes = []; uncaught = []; buffers = []; nextId = 1
    console.warn = () => {}
    dev = device()
    globalThis.Module.WebGPU = { device: dev }
})

test("a sim pass is drawn over the scene of its own frame, after the steps of that frame", async () => {
    const scene = texture("scene"), depth = texture("depth", "r32float"), id = await simPass()
    unityFrame(scene, "scene 1", () => draw(id, scene, depth))
    await settle()
    for (const n of [2, 3, 4]) {
        step(id)
        assert.equal(unityFrame(scene, "scene " + n, () => draw(id, scene, depth)), 1)
        assert.deepEqual(scene.holds, ["scene " + n, "sim " + (n - 1)])
    }
    assert.equal(lost, 0)
})

test("a step, a clear or a read inside Unity's frame leaves its batch where the programs find it", async () => {
    globalThis.GPUMapMode = { READ: 1 }
    const scene = texture("scene"), id = await simPass()
    unityFrame(scene, "scene", (enc) => {
        const unity = OJSL.batch
        assert.equal(unity?.enc, enc)
        step(id)
        assert.equal(OJSL.batch, unity, "after a step")
        lib.OneJS_SimPass_Clear(id, 0, 4)
        assert.equal(OJSL.batch, unity, "after a clear")
        lib.OneJS_SimPass_Read(id, 0, 4)
        assert.equal(OJSL.batch, unity, "after a read")
    })
})

test("a picture the pass cannot draw into costs Unity nothing and stops the pass", async () => {
    const scene = texture("scene"), depth = texture("depth", "r32float"), id = await simPass()
    depth.bad = true
    unityFrame(scene, "scene 1", () => draw(id, scene, depth))
    assert.deepEqual(scene.holds, ["scene 1"], "Unity's batch was drawn")
    await settle()
    assert.match(globalThis.OJSIM.passes[id].error, /bad pass/)
    assert.deepEqual(uncaught, [])
})

test("a new picture of a kind already checked is drawn at once, so a resize never blinks", async () => {
    const scene = texture("scene"), depth = texture("depth", "r32float"), id = await simPass()
    unityFrame(scene, "scene 1", () => draw(id, scene, depth))
    await settle()
    const bigger = texture("bigger"), deeper = texture("deeper", "r32float")
    assert.equal(unityFrame(bigger, "scene 2", () => draw(id, bigger, deeper)), 1)
    assert.deepEqual(bigger.holds, ["scene 2", "sim 0"])
})

test("a pass released in the frame that drew it is destroyed once the batch is sent", async () => {
    const scene = texture("scene"), depth = texture("depth", "r32float"), id = await simPass()
    unityFrame(scene, "scene 1", () => draw(id, scene, depth))
    await settle()
    unityFrame(scene, "scene 2", () => { draw(id, scene, depth); lib.OneJS_SimPass_Release(id); assert.ok(buffers.every((b) => !b.destroyed)) })
    assert.equal(lost, 0)
    assert.deepEqual(scene.holds, ["scene 2", "sim 0"])
    assert.ok(buffers.filter((b) => b.label.startsWith("sim ")).every((b) => b.destroyed))
})
