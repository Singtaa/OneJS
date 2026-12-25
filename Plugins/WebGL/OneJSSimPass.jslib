/**
 * Sim passes: a game's own particles, simulated by a compute shader and drawn
 * into the scene's picture, on Unity's own WebGPU device. onejs-play's
 * `scene.simPass` makes one; `Runtime/Models/ModelBridge.SimPass.cs` is the
 * only way in, and this object, like OJSL, lives in the framework closure, so
 * game code can reach none of it.
 *
 * One WGSL source, three entry points (`simulate`, `vs`, `fs`) and a fixed
 * layout in group 0, so nothing is guessed from the source:
 *
 *   compute  0 uniform block, 1 pool (storage, read_write)
 *   render   0 uniform block, 1 pool (read-only storage, vertex),
 *            2 scene depth (unfilterable float, fragment),
 *            3 Target { size: vec2f, yDown: f32, far: f32 } (vertex, fragment)
 *
 * The pool is one zeroed buffer of `slots * stride` bytes, bound read_write to
 * `simulate` and read-only to `vs`: WGSL allows the two declarations at one
 * binding while no entry point reaches both. A step writes the uniform block
 * and submits its dispatch at once, so steps run in the order they were taken,
 * each on its own uniforms (a queue write is ordered with the submits around
 * it). The draw is made once a frame from ModelBridge.RenderScene, after
 * Unity's camera has drawn the scene into its texture and before any program
 * reads it: four vertices an instance as a triangle strip, no culling, no
 * depth attachment, blended (one, one minus source alpha) onto the colour the
 * scene left (loadOp "load"), so no copy of the scene is made.
 *
 * Unity submits its frame at the end, and a draw submitted by itself would run
 * before it and be cleared away with the last frame's picture. So the draw is
 * recorded into the encoder Unity has open, as OJSL's programs are ("ON WEBGPU,
 * ORDER IS THE BATCH'S" in OneJSSLWeb.jslib): each kind of picture is checked on
 * a copy that is never sent before a draw into it joins the batch, and what a
 * waiting batch uses is held until it is sent. Steps, clears and reads take
 * encoders of their own that OJSL does not follow, or it would lose Unity's.
 *
 * It reads the same private handles OJSL checks at startup (Module.WebGPU.device
 * and lib_webgpu's wgpu table), through OJSL's own helpers.
 *
 * A device that changes under a pass (lost and remade) gets the pass rebuilt
 * empty on it, said once on the console; a scene texture resized in place is a
 * new GPUTexture, so the draw's bind group is remade whenever either texture is
 * not the one it was made for.
 */
var OneJSSimPassLibrary = {
    $OJSIM__deps: ["$OJSL"],
    $OJSIM: {
        passes: {},
        next: 1,
        reads: {},
        nextRead: 1,
        // The colour format Unity gives the scene's ARGBHalf texture on WebGPU,
        // built at create so `ready` means the pass will draw.
        sceneFormat: "rgba16float",

        say: function (p, message) {
            if (p.said) return
            p.said = true
            console.warn("[OneJS sim pass] pass " + p.id + ": " + message)
        },
        fail: function (p, message) {
            if (!p.error) p.error = message
            OJSIM.say(p, message)
            return -1
        },
        message: function (e) { return String(e && e.message ? e.message : e) },

        // Everything a pass holds on `dev`, made empty, with its pipelines
        // compiled off the frame; `ready` once all of them have landed.
        build: function (p, dev) {
            OJSL.watch(dev)
            p.dev = dev
            p.ready = false
            p.valid = {}
            p.renderPipelines = {}
            p.renderGroup = null
            p.groupFor = null
            var S = GPUShaderStage
            p.pool = dev.createBuffer({ label: "sim pool " + p.id, size: p.slots * p.stride, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_SRC | GPUBufferUsage.COPY_DST })
            p.uni = dev.createBuffer({ label: "sim uniforms " + p.id, size: p.uniformBytes, usage: GPUBufferUsage.UNIFORM | GPUBufferUsage.COPY_DST })
            p.target = dev.createBuffer({ label: "sim target " + p.id, size: 16, usage: GPUBufferUsage.UNIFORM | GPUBufferUsage.COPY_DST })
            p.computeLayout = dev.createBindGroupLayout({ label: "sim compute " + p.id, entries: [
                { binding: 0, visibility: S.COMPUTE, buffer: { type: "uniform" } },
                { binding: 1, visibility: S.COMPUTE, buffer: { type: "storage" } },
            ] })
            p.renderLayout = dev.createBindGroupLayout({ label: "sim render " + p.id, entries: [
                { binding: 0, visibility: S.VERTEX | S.FRAGMENT, buffer: { type: "uniform" } },
                { binding: 1, visibility: S.VERTEX, buffer: { type: "read-only-storage" } },
                { binding: 2, visibility: S.FRAGMENT, texture: { sampleType: "unfilterable-float" } },
                { binding: 3, visibility: S.VERTEX | S.FRAGMENT, buffer: { type: "uniform" } },
            ] })
            p.computeGroup = dev.createBindGroup({ layout: p.computeLayout, entries: [
                { binding: 0, resource: { buffer: p.uni } },
                { binding: 1, resource: { buffer: p.pool } },
            ] })
            // Its errors are said once, from getCompilationInfo, not again as the device's uncaptured error.
            dev.pushErrorScope("validation")
            var module = dev.createShaderModule({ code: p.wgsl, label: "sim " + p.id })
            dev.popErrorScope()
            module.getCompilationInfo().then(function (info) {
                var errs = info.messages.filter(function (m) { return m.type === "error" })
                if (errs.length) {
                    OJSIM.fail(p, "WGSL: " + errs.map(function (m) { return m.lineNum + ":" + m.linePos + " " + m.message }).join("; ").slice(0, 400))
                    return
                }
                return Promise.all([
                    dev.createComputePipelineAsync({
                        label: "sim " + p.id,
                        layout: dev.createPipelineLayout({ bindGroupLayouts: [p.computeLayout] }),
                        compute: { module: module, entryPoint: "simulate" },
                    }),
                    OJSIM.renderPipeline(p, dev, module, OJSIM.sceneFormat),
                ]).then(function (pipelines) {
                    if (p.dev !== dev || p.gone) return
                    p.compute = pipelines[0]
                    p.renderPipelines[OJSIM.sceneFormat] = pipelines[1]
                    p.module = module
                    p.ready = true
                })
            }).catch(function (e) { OJSIM.fail(p, "pipeline: " + OJSIM.message(e)) })
        },

        renderPipeline: function (p, dev, module, format) {
            var premultiplied = { srcFactor: "one", dstFactor: "one-minus-src-alpha", operation: "add" }
            return dev.createRenderPipelineAsync({
                label: "sim " + p.id + " " + format,
                layout: dev.createPipelineLayout({ bindGroupLayouts: [p.renderLayout] }),
                vertex: { module: module, entryPoint: "vs" },
                fragment: { module: module, entryPoint: "fs", targets: [{ format: format, blend: { color: premultiplied, alpha: premultiplied } }] },
                primitive: { topology: "triangle-strip", cullMode: "none" },
            })
        },

        // The pass on the device that is current, rebuilt empty when the device changed under it.
        on: function (p) {
            if (p.error || p.gone) return null
            var dev = OJSL.device()
            if (!dev) return null
            if (dev !== p.dev) {
                OJSIM.free(p)
                console.warn("[OneJS sim pass] pass " + p.id + ": the graphics device changed, so the pass was rebuilt empty on the new one")
                OJSIM.build(p, dev)
            }
            return dev
        },

        free: function (p) {
            if (p.pool) p.pool.destroy()
            if (p.uni) p.uni.destroy()
            if (p.target) p.target.destroy()
            p.pool = p.uni = p.target = null
            p.ready = false
        },

        string: function (s) {
            var len = lengthBytesUTF8(s) + 1
            var ptr = _malloc(len)
            stringToUTF8(s, ptr, len)
            return ptr
        },
    },

    /** "" when this page can run sim passes, or "unavailable: <why>". */
    OneJS_SimPass_Check__deps: ["$OJSIM"],
    OneJS_SimPass_Check: function () {
        var r = ""
        try {
            var dev = OJSL.device()
            if (typeof GPUDevice === "undefined" || !dev || !(dev instanceof GPUDevice)) r = "unavailable: this page draws with WebGL 2, and a sim pass needs WebGPU"
            else if (typeof wgpu === "undefined") r = "unavailable: no wgpu table in this build"
        } catch (e) {
            r = "unavailable: " + e
        }
        return OJSIM.string(r)
    },

    /** A pass, always: one that could not be made says why from Status. */
    OneJS_SimPass_Create__deps: ["$OJSIM"],
    OneJS_SimPass_Create: function (wgslPtr, slots, stride, uniformBytes) {
        var p = { id: OJSIM.next++, wgsl: UTF8ToString(wgslPtr), slots: slots, stride: stride, uniformBytes: uniformBytes,
            instances: slots, error: "", said: false, gone: false, ready: false, dev: null }
        OJSIM.passes[p.id] = p
        try {
            var dev = OJSL.device()
            if (!dev) OJSIM.fail(p, "unavailable: there is no WebGPU device")
            else OJSIM.build(p, dev)
        } catch (e) {
            OJSIM.fail(p, OJSIM.message(e))
        }
        return p.id
    },

    /** "" ready, "compiling", or why it never will be. */
    OneJS_SimPass_Status__deps: ["$OJSIM"],
    OneJS_SimPass_Status: function (id) {
        var p = OJSIM.passes[id]
        return OJSIM.string(!p ? "this sim pass was released" : p.error ? p.error : p.ready ? "" : "compiling")
    },

    /** Writes `count` floats of uniforms and runs `simulate` over `groups` workgroups; 0 groups only writes. */
    OneJS_SimPass_Step__deps: ["$OJSIM"],
    OneJS_SimPass_Step: function (id, uniformsPtr, count, groups) {
        var p = OJSIM.passes[id]
        if (!p) return
        try {
            var dev = OJSIM.on(p)
            if (!dev || !p.ready) return
            // A copy: the heap view would be read when the queue runs, and the heap may move.
            dev.queue.writeBuffer(p.uni, 0, HEAPF32.slice(uniformsPtr >> 2, (uniformsPtr >> 2) + count))
            if (groups <= 0) return
            var enc = OJSL.makeEncoder({ label: "sim step " + p.id })
            var pass = enc.beginComputePass({ label: "sim step " + p.id })
            pass.setPipeline(p.compute)
            pass.setBindGroup(0, p.computeGroup)
            pass.dispatchWorkgroups(groups)
            pass.end()
            dev.queue.submit([enc.finish()])
        } catch (e) {
            OJSIM.fail(p, "step: " + OJSIM.message(e))
        }
    },

    OneJS_SimPass_Instances__deps: ["$OJSIM"],
    OneJS_SimPass_Instances: function (id, count) {
        var p = OJSIM.passes[id]
        if (p) p.instances = count
    },

    /** Zeroes `bytes` of the pool from `offset`, in order with the steps around it. */
    OneJS_SimPass_Clear__deps: ["$OJSIM"],
    OneJS_SimPass_Clear: function (id, offset, bytes) {
        var p = OJSIM.passes[id]
        if (!p) return
        try {
            var dev = OJSIM.on(p)
            if (!dev || !p.pool) return
            var enc = OJSL.makeEncoder({ label: "sim clear " + p.id })
            enc.clearBuffer(p.pool, offset, bytes)
            dev.queue.submit([enc.finish()])
        } catch (e) {
            OJSIM.fail(p, "clear: " + OJSIM.message(e))
        }
    },

    /**
     * Draws pass `id` into the RenderTexture whose native pointer is `color`,
     * reading the depth texture `depth`. 1 drew, 0 not this frame, -1 never.
     */
    OneJS_SimPass_Draw__deps: ["$OJSIM"],
    OneJS_SimPass_Draw: function (id, color, depth, w, h, yDown, far) {
        var p = OJSIM.passes[id]
        if (!p) return -1
        if (p.error) return -1
        try {
            var dev = OJSIM.on(p)
            if (!dev || !p.ready || p.instances <= 0) return 0
            var ct = OJSL.gpuTexture(color)
            var dt = OJSL.gpuTexture(depth)
            if (!ct) return OJSIM.fail(p, "the scene's picture has no GPU texture")
            if (!dt) return OJSIM.fail(p, "the scene's depth has no GPU texture")
            var pl = p.renderPipelines[ct.format]
            if (pl === undefined) {
                p.renderPipelines[ct.format] = null
                OJSIM.renderPipeline(p, dev, p.module, ct.format).then(function (made) {
                    if (p.dev === dev) p.renderPipelines[ct.format] = made
                }, function (e) { OJSIM.fail(p, "pipeline: " + OJSIM.message(e)) })
                return 0
            }
            if (pl === null) return 0
            if (p.groupFor !== dt) {
                p.renderGroup = dev.createBindGroup({ layout: p.renderLayout, entries: [
                    { binding: 0, resource: { buffer: p.uni } },
                    { binding: 1, resource: { buffer: p.pool } },
                    { binding: 2, resource: dt.createView() },
                    { binding: 3, resource: { buffer: p.target } },
                ] })
                p.groupFor = dt
            }
            dev.queue.writeBuffer(p.target, 0, new Float32Array([w, h, yDown, far]))
            var record = function (enc) {
                var pass = enc.beginRenderPass({ label: "sim draw " + p.id, colorAttachments: [{ view: ct.createView(), loadOp: "load", storeOp: "store" }] })
                pass.setPipeline(pl)
                pass.setBindGroup(0, p.renderGroup)
                pass.draw(4, p.instances)
                pass.end()
                return enc
            }
            // Everything validation can object to about the two pictures, so a
            // resize, which makes new ones of the same kind, misses no frame.
            var kind = [ct.format, ct.usage, ct.sampleCount, ct.mipLevelCount, dt.format, dt.usage, dt.sampleCount].join(" ")
            if (p.valid[kind] === undefined) {
                p.valid[kind] = false
                dev.pushErrorScope("validation")
                record(OJSL.makeEncoder()).finish()
                dev.popErrorScope().then(function (err) {
                    if (err) OJSIM.fail(p, "draw: " + err.message)
                    else if (p.dev === dev) p.valid[kind] = true
                })
            }
            if (!p.valid[kind]) return 0
            var batch = OJSL.batch
            if (batch && batch.inPass) {
                // Nothing can be recorded beside an open pass, and a batch of its own would be drawn over.
                OJSIM.say(p, "draw: Unity had a render pass open after the scene, so the frame went without this one")
                return 0
            }
            if (!batch) {
                // Unity has sent everything it recorded, so a batch of its own comes after the scene.
                dev.queue.submit([record(OJSL.makeEncoder({ label: "sim draw " + p.id })).finish()])
                return 1
            }
            record(batch.enc)
            var used = [ct, dt, p.uni, p.pool, p.target]
            for (var i = 0; i < used.length; i++) OJSL.hold(used[i], batch)
            return 1
        } catch (e) {
            return OJSIM.fail(p, "draw: " + OJSIM.message(e))
        }
    },

    /** Starts copying `bytes` of the pool from `offset` back; ReadResult answers with the ticket. */
    OneJS_SimPass_Read__deps: ["$OJSIM"],
    OneJS_SimPass_Read: function (id, offset, bytes) {
        var ticket = OJSIM.nextRead++
        var p = OJSIM.passes[id]
        try {
            var dev = p ? OJSIM.on(p) : null
            if (!p) OJSIM.reads[ticket] = "!this sim pass was released"
            else if (p.error) OJSIM.reads[ticket] = "!" + p.error
            else if (!dev || !p.pool) OJSIM.reads[ticket] = "!there is no WebGPU device"
            else {
                OJSIM.reads[ticket] = null
                var staging = dev.createBuffer({ label: "sim read " + p.id, size: bytes, usage: GPUBufferUsage.MAP_READ | GPUBufferUsage.COPY_DST })
                var enc = OJSL.makeEncoder({ label: "sim read " + p.id })
                enc.copyBufferToBuffer(p.pool, offset, staging, 0, bytes)
                dev.queue.submit([enc.finish()])
                staging.mapAsync(GPUMapMode.READ).then(function () {
                    OJSIM.reads[ticket] = Array.prototype.join.call(new Int32Array(staging.getMappedRange().slice(0)), ",")
                    staging.destroy()
                }, function (e) {
                    OJSIM.reads[ticket] = "!" + OJSIM.message(e)
                    staging.destroy()
                })
            }
        } catch (e) {
            OJSIM.reads[ticket] = "!" + OJSIM.message(e)
        }
        return ticket
    },

    /** "?" while the copy is on its way, "!<why>" when it failed, else the words as int32 bit patterns. Answered once. */
    OneJS_SimPass_ReadResult__deps: ["$OJSIM"],
    OneJS_SimPass_ReadResult: function (ticket) {
        var r = OJSIM.reads[ticket]
        if (r === null) return OJSIM.string("?")
        if (r === undefined) return OJSIM.string("!no such read")
        delete OJSIM.reads[ticket]
        return OJSIM.string(r)
    },

    OneJS_SimPass_Release__deps: ["$OJSIM"],
    OneJS_SimPass_Release: function (id) {
        var p = OJSIM.passes[id]
        if (!p) return
        delete OJSIM.passes[id]
        p.gone = true
        OJSIM.free(p)
    },
}

mergeInto(LibraryManager.library, OneJSSimPassLibrary)
