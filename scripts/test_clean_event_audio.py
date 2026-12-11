"""Regression checks for action audio accidentally copied into click repairs."""
from pathlib import Path
import importlib.util
import sys
import unittest
import numpy as np

target = Path(sys.argv.pop(1)) if len(sys.argv) > 1 and sys.argv[1].endswith(".py") else Path(__file__).with_name("clean_event_audio.py")
spec = importlib.util.spec_from_file_location("clean_event_audio", target)
cleaner = importlib.util.module_from_spec(spec)
spec.loader.exec_module(cleaner)

class DonorSafetyTests(unittest.TestCase):
    def fixture(self):
        sr = cleaner.SR
        x = np.random.default_rng(7).normal(0, 0.0003, sr * 8)
        t = np.arange(sr * 2) / sr
        x[2*sr:4*sr] += 0.25 * np.sin(2*np.pi*220*t)
        clicks = [(t, 1.0, 10) for t in (.4, .8, 1.2, 6.0, 6.4, 7.0, 7.5)]
        for t, _, _ in clicks:
            x[int(t*sr):int(t*sr)+30] += 0.05
        return x, clicks

    def test_quiet_clicks_never_receive_loud_vowel(self):
        x, clicks = self.fixture()
        y, changed = cleaner.inpaint_splice(x, clicks)
        self.assertTrue(changed)
        for t, _, _ in clicks:
            segment = y[int((t+.008)*cleaner.SR):int((t+.025)*cleaner.SR)]
            self.assertLess(np.sqrt(np.mean(segment**2)), .002,
                            "a click repair copied audible action/voice into quiet room tone")

    def test_samples_outside_repairs_are_untouched(self):
        x, clicks = self.fixture()
        y, _ = cleaner.inpaint_splice(x, clicks)
        mask = np.ones(len(x), dtype=bool)
        for t, _, _ in clicks:
            c = int(t*cleaner.SR)
            mask[max(0,c-int(.008*cleaner.SR)):c+int(.042*cleaner.SR)] = False
        np.testing.assert_array_equal(x[mask], y[mask])

    def test_protected_action_is_bit_exact(self):
        x, clicks = self.fixture()
        clicks += [(2.5, 1.0, 10)]
        y, _ = cleaner.inpaint_splice(x, clicks, protected_ranges=((2,4),))
        np.testing.assert_array_equal(x[2*cleaner.SR:4*cleaner.SR],
                                      y[2*cleaner.SR:4*cleaner.SR])

    def test_no_safe_bed_leaves_track_unchanged(self):
        x = np.ones(cleaner.SR) * .01
        clicks = [(t, 1, 10) for t in np.arange(0,1,.1)]
        y, changed = cleaner.inpaint_splice(x, clicks)
        self.assertFalse(changed)
        np.testing.assert_array_equal(x,y)

if __name__ == "__main__":
    unittest.main()
