// node --test "Tests/WebGL~/wheel.test.mjs"
//
// Runs the bootstrap in a stubbed page and feeds its wheel listener what browsers send. Whatever the browser, the
// notches it hands Unity plus what it reports to C# as owed have to add up to the travel the page was asked for.
import { test, beforeEach } from "node:test"
import assert from "node:assert/strict"
import fs from "node:fs"
import vm from "node:vm"

const source = fs.readFileSync(new URL("../../Resources/OneJS/QuickJSBootstrap.js.txt", import.meta.url), "utf8")

const NOTCH = 4
let listener, canvas, sent, report

function boot() {
    class WheelEvent {
        constructor(type, init) { Object.assign(this, init, { type }) }
    }
    const page = {
        console, performance, URL, URLSearchParams, MessageChannel, setTimeout, clearTimeout, setInterval, clearInterval, queueMicrotask,
        WheelEvent,
        requestAnimationFrame: () => 1,
        cancelAnimationFrame: () => {},
        document: {
            addEventListener: (type, cb) => { if (type === "wheel") listener = cb },
            removeEventListener: () => {},
        },
        __cs_invoke: (type, member, _kind, _static, _handle, args) => {
            if (type === "OneJS.WheelScroll" && member === "ReportPage") {
                const [owedX, owedY, notch, ratio, notched] = args
                report = { owedX, owedY, notch, ratio, notched }
            }
        },
    }
    page.window = page
    vm.runInNewContext(source, page)
}

beforeEach(() => {
    listener = report = null
    sent = []
    canvas = {
        tagName: "CANVAS", width: 1600, clientHeight: 600,
        getBoundingClientRect: () => ({ width: 800 }),
        dispatchEvent: (e) => { sent.push(e) },
    }
    boot()
})

function wheel(init) {
    const e = {
        target: canvas, deltaX: 0, deltaY: 0, deltaMode: 0, wheelDeltaX: 0, wheelDeltaY: 0, clientX: 1, clientY: 2,
        prevented: false,
        preventDefault() { this.prevented = true },
        stopImmediatePropagation() {},
        ...init,
    }
    listener(e)
    return e
}

const travelY = () => sent.reduce((sum, e) => sum + e.deltaY, 0) + report.owedY
const travelX = () => sent.reduce((sum, e) => sum + e.deltaX, 0) + report.owedX

test("small moves add up exactly, a change of direction included", () => {
    const moves = [1, 1, 1, 2, 5, 3, -1, -1, -7, 2, 0.5, 40]
    for (const deltaY of moves) wheel({ deltaY, wheelDeltaY: deltaY * -3 })
    assert.equal(travelY(), moves.reduce((a, b) => a + b, 0))
    assert.ok(sent.every((e) => Math.abs(e.deltaY) === NOTCH))
})

test("a move smaller than a notch reaches the game, as a notch and how far that is ahead", () => {
    wheel({ deltaY: 1, wheelDeltaY: -3 })
    assert.equal(sent.length, 1)
    assert.deepEqual(report, { owedX: 0, owedY: 1 - NOTCH, notch: NOTCH, ratio: 2, notched: false })
    wheel({ deltaY: 1, wheelDeltaY: -3 })
    assert.equal(sent.length, 1, "the notch covers this one too")
    assert.equal(travelY(), 2)
})

test("a small move after a pause reaches the game as well", async () => {
    wheel({ deltaY: 1 })
    await new Promise((done) => setTimeout(done, 130))
    wheel({ deltaY: 1 })
    assert.equal(sent.length, 2)
    assert.equal(travelY(), 2)
})

test("a notch of 100 px is 25 notches of ours, as before", () => {
    wheel({ deltaY: 100, wheelDeltaY: -120 })
    assert.equal(sent.length, 25)
    assert.equal(report.owedY, 0)
})

test("both axes are carried apart", () => {
    wheel({ deltaX: 10, deltaY: -3 })
    assert.equal(travelX(), 10)
    assert.equal(travelY(), -3)
})

test("a wheel's notch is told from a trackpad's move", () => {
    const kinds = [
        ["Windows wheel", { deltaY: 100, wheelDeltaY: -120 }, true],
        ["Windows wheel at 125%", { deltaY: 80, wheelDeltaY: -120 }, true],
        ["Mac wheel, slow", { deltaY: 4.000244140625, wheelDeltaY: -12 }, true],
        ["Mac wheel, faster", { deltaY: 40 * 78644 / 65536, wheelDeltaY: -144 }, true],
        ["Mac trackpad", { deltaY: 7, wheelDeltaY: -21 }, false],
        ["Mac trackpad sideways", { deltaX: 7, wheelDeltaX: -21 }, false],
        ["Windows touchpad", { deltaY: 1.3333333730697632, wheelDeltaY: -2 }, false],
        ["Firefox lines", { deltaY: 3, deltaMode: 1, wheelDeltaY: undefined }, true],
    ]
    for (const [name, init, notched] of kinds) {
        wheel(init)
        assert.equal(report.notched, notched, name)
    }
})

test("Firefox is asked for the deltas first, so it answers in pixels", () => {
    let asked = false
    const e = {
        target: canvas, deltaX: 0, wheelDeltaX: 0, wheelDeltaY: -120, preventDefault() {}, stopImmediatePropagation() {},
        get deltaY() { return asked ? 3 : 102 },
        get deltaMode() { asked = true; return 0 },
    }
    listener(e)
    assert.equal(travelY(), 102)
})

test("a browser that sends lines scrolls 40 px for each", () => {
    wheel({ deltaY: 3, deltaMode: 1 })
    assert.equal(travelY(), 120)
})

test("a wheel anywhere but the canvas is left to the page", () => {
    const e = wheel({ deltaY: 100, target: { tagName: "DIV" } })
    assert.equal(e.prevented, false)
    assert.equal(sent.length, 0)
    assert.equal(report, null)
})
