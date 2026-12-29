// node --test "Tests/WebGL~/event-dispatch.test.mjs"
//
// Runs the whole bootstrap in a fresh realm against a fake C# side, and sends events as QuickJSUIBridge does:
// to the nearest element that has a handle. Only NodeBridge.ControlOf is faked, from the tree each test names;
// what it answers for real controls is checked in QuickJSFastPathPlaymodeTests.
import { test } from "node:test"
import assert from "node:assert/strict"
import fs from "node:fs"
import vm from "node:vm"

const source = fs.readFileSync(new URL("../../Resources/OneJS/QuickJSBootstrap.js.txt", import.meta.url), "utf8")

const ROOT = 1, FIELD = 2, INPUT = 3, TEXT = 4, PANEL = 5
const EVT_FOCUS = 20, EVT_BLUR = 21

/** A realm with the bootstrap in it. `controls` maps the handle of a control's part to the control's. */
function boot(controls) {
    const asked = []
    const realm = vm.createContext({ console })
    realm.__cs_invoke = (type, member, _kind, _isStatic, _target, args) => {
        if (type === "OneJS.NodeBridge" && member === "ControlOf") {
            asked.push(args[0])
            return controls[args[0]] ?? 0
        }
        return null
    }
    vm.runInContext(source, realm)
    const heard = []
    return {
        asked, heard,
        send: realm.__dispatchEvent,
        sendFast: realm.__dispatchEventFast,
        link: realm.__eventAPI.setParent,
        listen(handle, type, then = () => {}) {
            realm.__eventAPI.addEventListener({ __csHandle: handle }, type, (e) => {
                heard.push(`${type} on ${e.currentTarget} from ${e.target}`)
                then(e)
            })
        },
    }
}

/** A TextField in a panel, as a renderer places it. JS holds its input (inputStyle) and its text (placeholder). */
function bootField() {
    const app = boot({ [INPUT]: FIELD, [TEXT]: FIELD })
    app.link(FIELD, PANEL)
    app.link(PANEL, ROOT)
    return app
}

for (const [name, part] of [["input", INPUT], ["text", TEXT]]) {
    test(`a key on a field's ${name} reaches the field once, as its target, and bubbles on`, () => {
        const app = bootField()
        for (const handle of [FIELD, PANEL]) app.listen(handle, "keydown")
        app.send(part, "keydown", { key: "Return" })
        assert.deepEqual(app.heard, ["keydown on 2 from 2", "keydown on 5 from 2"])
    })

    test(`focus and blur on a field's ${name} reach the field once and stop there`, () => {
        const app = bootField()
        for (const type of ["focus", "blur", "focusin", "focusout"]) {
            app.listen(FIELD, type)
            app.listen(PANEL, type)
        }
        app.sendFast(EVT_FOCUS, part)
        app.send(part, "focusin", {})
        app.sendFast(EVT_BLUR, part)
        app.send(part, "focusout", {})
        assert.deepEqual(app.heard, [
            "focus on 2 from 2", "focusin on 2 from 2", "focusin on 5 from 2",
            "blur on 2 from 2", "focusout on 2 from 2", "focusout on 5 from 2",
        ])
    })
}

test("an event the bridge already names the field for is the same as one on its part", () => {
    const app = bootField()
    app.listen(FIELD, "keydown")
    app.listen(FIELD, "focus")
    app.send(FIELD, "keydown", {})
    app.send(FIELD, "focus", {})
    assert.deepEqual(app.heard, ["keydown on 2 from 2", "focus on 2 from 2"])
    assert.deepEqual(app.asked, [], "an element with a parent link is never asked about")
})

test("a part's own handler runs first, with the part as target", () => {
    const app = bootField()
    for (const type of ["keydown", "focus"]) {
        app.listen(TEXT, type)
        app.listen(FIELD, type)
    }
    app.send(TEXT, "keydown", {})
    app.send(TEXT, "focus", {})
    assert.deepEqual(app.heard, [
        "keydown on 4 from 4", "keydown on 2 from 2",
        "focus on 4 from 4", "focus on 2 from 2",
    ])
})

test("stopPropagation on a part keeps the event from the field, and both flags come back", () => {
    const app = bootField()
    app.listen(TEXT, "keydown", (e) => { e.preventDefault(); e.stopPropagation() })
    app.listen(FIELD, "keydown")
    assert.equal(app.send(TEXT, "keydown", {}), 3)
    assert.deepEqual(app.heard, ["keydown on 4 from 4"])
})

test("preventDefault on the field is reported for an event on its part", () => {
    const app = bootField()
    app.listen(FIELD, "keydown", (e) => e.preventDefault())
    assert.equal(app.send(TEXT, "keydown", {}), 2)
})

test("a part's enter, leave and geometry stay its own: the field gets one of each itself", () => {
    const app = bootField()
    const types = ["pointerenter", "pointerleave", "mouseenter", "mouseleave", "geometrychanged"]
    for (const type of types) {
        app.listen(FIELD, type)
        app.send(TEXT, type, {})
    }
    assert.deepEqual(app.heard, [])
})

test("an element of no control neither bubbles nor passes focus on without a parent link", () => {
    const app = boot({})
    for (const type of ["click", "blur"]) {
        app.listen(PANEL, type)
        app.listen(ROOT, type)
        app.send(PANEL, type, {})
    }
    assert.deepEqual(app.heard, ["click on 5 from 5", "blur on 5 from 5"])
})

test("the top of a linked tree is not asked about on the way up", () => {
    const app = bootField()
    app.send(PANEL, "pointermove", {})
    assert.deepEqual(app.asked, [])
})
