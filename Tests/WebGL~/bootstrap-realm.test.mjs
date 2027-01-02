// node --test "Tests/WebGL~"
//
// Runs QuickJSBootstrap.js in a node realm standing in for the page's, as WebGL's qjs_eval runs it, with C#'s
// handle table stubbed as a refcount per handle. On WebGL a context created while no context holds the page realm
// takes it, even while another context lives in an iframe realm, so the page realm runs the bootstrap once per
// context that takes it.
import { test } from "node:test"
import assert from "node:assert/strict"
import fs from "node:fs"
import vm from "node:vm"

const bootstrap = fs.readFileSync(new URL("../../Resources/OneJS/QuickJSBootstrap.js.txt", import.meta.url), "utf8")

// A page realm whose C# side has one static `Instance` per type, each a handle of its own.
function pageRealm() {
    const refs = new Map()
    const handles = { "Probe.First": 7, "Probe.Next": 8 }
    const g = {
        console, performance, queueMicrotask, setTimeout, clearTimeout, setInterval, clearInterval,
        requestAnimationFrame: (f) => setTimeout(() => f(performance.now()), 16),
        cancelAnimationFrame: (id) => clearTimeout(id),
        __cs_invoke(typeName, member, kind) {
            if (kind === 6) return typeName in handles      // is a type
            if (kind === 7) return false                     // is an enum
            if (member === "Instance") {
                const h = handles[typeName]
                refs.set(h, (refs.get(h) || 0) + 1)         // RegisterObject
                return { __csHandle: h, __csType: typeName }
            }
            return null
        },
        __releaseHandle(h) { refs.set(h, (refs.get(h) || 0) - 1) },
        __registerCallback() { return 1 },
        __unregisterCallback() {},
    }
    g.globalThis = g
    g.window = g
    const realm = vm.createContext(g)
    const run = (code) => vm.runInContext(code, realm)
    // A context taking the realm, and its dispose (QuickJSContext.Dispose, then qjs_destroy)
    const create = () => run(bootstrap)
    const dispose = () => { run("__releaseAllHandles()"); run("__teardownTimers()") }
    return { run, create, dispose, refs, handles }
}

test("a context that takes the page realm after another gives back what it got through CS", () => {
    const page = pageRealm()
    page.create()
    page.run("globalThis.first = CS.Probe.First.Instance")
    page.dispose()

    page.create()
    page.run("globalThis.next = CS.Probe.Next.Instance")
    assert.equal(page.refs.get(8), 1)
    page.dispose()

    assert.equal(page.refs.get(8), 0, "the second context's dispose did not give back the object it got through CS")
})

test("a context that takes the page realm after another gives back nothing of the first's", () => {
    const page = pageRealm()
    page.create()
    page.run("globalThis.first = CS.Probe.First.Instance")
    page.dispose()
    assert.equal(page.refs.get(7), 0)

    page.create()
    page.run("globalThis.next = CS.Probe.Next.Instance")
    page.run("releaseObject(next)")
    page.dispose()

    assert.equal(page.refs.get(7), 0, "the first context's object was given back twice")
    assert.equal(page.refs.get(8), 0)
})

test("a setImmediate set from inside another runs in a context that takes the page realm after another", async () => {
    const page = pageRealm()
    page.create()
    page.dispose()

    page.create()
    page.run("globalThis.ran = []; setImmediate(() => { ran.push(1); setImmediate(() => ran.push(2)) })")
    await new Promise((resolve) => setTimeout(resolve, 0))
    page.run("__tick(performance.now())")
    page.run("__tick(performance.now())")
    page.dispose()

    assert.equal(page.run("JSON.stringify(ran)"), "[1,2]",
        "the nested setImmediate went to the disposed context's queue, which no tick drains")
})

test("a page's own setImmediate is kept", () => {
    const page = pageRealm()
    page.run("globalThis.setImmediate = function pageImmediate() {}")
    page.create()
    assert.equal(page.run("setImmediate.name"), "pageImmediate")
    page.dispose()
})

test("releasing a proxy a disposed context left in the page realm gives back nothing of the next context's", () => {
    const page = pageRealm()
    page.create()
    page.run("globalThis.first = CS.Probe.First.Instance")
    page.dispose()
    assert.equal(page.refs.get(7), 0)

    // The last bridge going clears C#'s handle table, so numbering starts again and
    // the next context's object can get the number the first one had
    page.handles["Probe.Next"] = 7
    page.create()
    page.run("globalThis.next = CS.Probe.Next.Instance")
    assert.equal(page.refs.get(7), 1)
    page.run("releaseObject(first)")

    assert.equal(page.refs.get(7), 1, "the old proxy gave back the next context's reference")
    assert.equal(page.run("CS.Probe.Next.Instance === next"), true, "the next context's proxy was dropped from its cache")
    page.dispose()
    assert.equal(page.refs.get(7), 0)
})

test("a copy of a proxy's target gives back nothing", () => {
    const page = pageRealm()
    page.create()
    page.run("globalThis.first = CS.Probe.First.Instance")
    page.run("releaseObject({ ...first.__csTarget })")

    assert.equal(page.refs.get(7), 1, "the copy gave back the proxy's reference")
    page.run("first.release()")
    assert.equal(page.refs.get(7), 0)
    page.dispose()
    assert.equal(page.refs.get(7), 0)
})
