using NUnit.Framework;

namespace OneJS.Tests {
    /// <summary>
    /// How WheelReader tells a wheel from a trackpad in the ticks Unity reports, and what a tick is worth.
    /// </summary>
    [TestFixture]
    public class WheelReaderTests {
        // Unity divides a trackpad's points by 20, and a UI Toolkit event carries three times the ticks.
        static float Trackpad(int points) => points / 20f * 3f / 3f;

        // macOS gives a wheel's lines in 1/65536ths, so a slow notch of 0.1 lines is 6554 of them.
        static float Lines(float lines) => (float)System.Math.Round(lines * 65536.0) / 65536f * 3f / 3f;

        [Test]
        public void Mac_TrackpadPoints_AreOnePointEach_AndDoNotGlide() {
            var reader = new WheelReader();
            foreach (int points in new[] { 1, 2, 3, 7, 11, 24, 63, 99, 180, -1, -2, -13 }) {
                float ticks = Trackpad(points);
                Assert.AreEqual(points, ticks * reader.ReadMac(ticks, out bool notched), 0.001f);
                Assert.IsFalse(notched, $"{points} points read as a wheel");
            }
        }

        [Test]
        public void Mac_WheelLines_AreFortyPointsEach_AndGlide() {
            var reader = new WheelReader();
            reader.ReadMac(Trackpad(3), out _);
            foreach (float lines in new[] { 0.1f, 0.3f, 1.2f, 4.7f, -0.1f, -2.6f }) {
                float ticks = Lines(lines);
                Assert.AreEqual(lines * 40f, ticks * reader.ReadMac(ticks, out bool notched), 0.01f);
                Assert.IsTrue(notched, $"{lines} lines read as a trackpad");
            }
        }

        [Test]
        public void Mac_WholeTicks_KeepTheDeviceLastSeen() {
            // 20 points and one line are the same number.
            var reader = new WheelReader();
            reader.ReadMac(Trackpad(3), out _);
            Assert.AreEqual(20f, reader.ReadMac(1f, out bool notched));
            Assert.IsFalse(notched);
            reader.ReadMac(Lines(0.1f), out _);
            Assert.AreEqual(40f, reader.ReadMac(1f, out notched));
            Assert.IsTrue(notched);
        }

        [Test]
        public void Elsewhere_ANotchIsAHundredPoints_AndOnlyWholeOnesGlide() {
            Assert.AreEqual(100f, WheelReader.ReadOther(1f, out bool notched));
            Assert.IsTrue(notched);
            WheelReader.ReadOther(-3f, out notched);
            Assert.IsTrue(notched);
            Assert.AreEqual(100f, WheelReader.ReadOther(0.25f, out notched));
            Assert.IsFalse(notched);
        }
    }
}
