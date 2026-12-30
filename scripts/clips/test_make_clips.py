"""Day 34: tests of the clip maker. Run: python -m unittest discover -s scripts/clips"""
import contextlib, io, json, shutil, subprocess, sys, tempfile, unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import make_clips as m


class Pauses(unittest.TestCase):
    LOG = 'x silence_start: 1.5\ny silence_end: 2.0 | silence_duration: 0.5\nz silence_start: 9.7'

    def test_the_log_becomes_pauses_and_an_open_one_stays_open(self):
        self.assertEqual(m.silences(self.LOG), [(1.5, 2.0), (9.7, float('inf'))])

    def lines(self, *rows):
        return [{'start': a, 'end': b, 'text': t} for a, b, t in rows]

    def test_a_comma_nearer_to_the_subtitle_time_does_not_win(self):
        # spoken at an even pace: "For food," ends at 5.5 and "matter." at 6.5; the subtitles say 5.9
        said = self.lines((0.3, 4.9, 'Stock at the shop is low today.'), (4.9, 5.9, 'For food, lots matter.'), (5.9, 9.9, 'Every order takes the first lot.'))
        got = m.align(said, [(0, 0.3), (4.5, 5.0), (5.5, 5.8), (6.5, 7.0), (10.5, 11.0)], 11.0)
        self.assertEqual([(x['start'], x['end']) for x in got], [(0.3, 4.5), (5.0, 6.5), (7.0, 10.5)])
        self.assertTrue(all(x['before'] and x['after'] for x in got))

    def test_without_pauses_the_subtitle_times_stay(self):
        got = m.align(self.lines((1, 5, 'One two three.'), (5, 9, 'Four five six.')), [], 60)
        self.assertEqual([(x['start'], x['end'], x['before'], x['after']) for x in got], [(1, 5, False, False), (5, 9, False, False)])

    def test_subtitles_that_overlap_do_not_break_it(self):
        self.assertEqual(len(m.align(self.lines((1, 9, 'One.'), (1.01, 1.03, 'Two.'), (1.02, 1.04, 'Three.')), [], 60)), 3)

    def test_the_cut_leaves_a_little_silence_and_nothing_of_the_neighbours(self):
        got = m.align(self.lines((0, 4.6, 'One two three.'), (5.3, 9, 'One two three.'), (9.05, 13, 'One two three.')), [], 60)
        self.assertEqual(m.edges(got, 2, 2, 60), (5.15, 9.05))
        self.assertEqual(m.edges(got, 1, 1, 60), (0.0, 4.9))
        self.assertEqual(m.edges(got, 3, 3, 13.1), (9.0, 13.1))      # the video ends first


class Captions(unittest.TestCase):
    def test_two_to_five_words_at_a_time(self):
        self.assertEqual(m.chunks('Each lot has a best-before date, and every order'.split()),
                         [['Each', 'lot', 'has', 'a', 'best-before'], ['date,', 'and', 'every', 'order']])
        self.assertEqual(m.chunks(['One', 'two.', 'Three']), [['One', 'two.', 'Three']])

    def test_each_word_has_its_time_and_commas_take_the_pauses(self):
        timed = m.word_times({'start': 0, 'end': 5, 'text': 'For food, lots matter.'}, [(1.0, 3.0), (5.0, 5.4)])
        self.assertEqual([w for w, _, _ in timed], ['For', 'food,', 'lots', 'matter.'])
        self.assertEqual([(a, b) for _, a, b in timed], [(0, 0.5), (0.5, 1.0), (3.0, 3.0 + 2 / 3), (3.0 + 2 / 3, 5.0)])
        # pauses that don't match the commas: the time is shared over the whole sentence
        self.assertEqual(m.word_times({'start': 0, 'end': 4, 'text': 'For food, lots matter now'}, [])[-1][2], 4)

    def test_the_word_that_is_said_is_yellow(self):
        ass = m.subtitles('Hook', [{'start': 10, 'end': 12, 'text': 'Two words'}], 10, 2, 'blur', '', False)
        self.assertIn(m.YELLOW + 'Two' + m.WHITE + ' words', ass)
        self.assertIn('Two ' + m.YELLOW + 'words' + m.WHITE, ass)

    def test_text_cannot_become_a_command(self):
        ass = m.subtitles(r'{\fs900}Big\N', [{'start': 0, 'end': 2, 'text': r'{\p1}m 0 0'}], 0, 2, 'blur', '', False)
        self.assertNotIn(r'{\fs900}', ass)
        self.assertNotIn(r'{\p1}', ass)
        self.assertIn('(/fs900)Big/N', ass)

    def test_times(self):
        self.assertEqual(m.stamp(3661.239), '1:01:01.24')
        self.assertEqual(m.stamp(59.999), '0:01:00.00')


class Camera(unittest.TestCase):
    LINES = [{'start': 0, 'end': 4, 'text': 'The AI writes the pitch, but nothing goes live alone.'}, {'start': 4.5, 'end': 8, 'text': 'A manager approves.'}]
    BOX, OTHER = [100, 100, 400, 200], [900, 100, 400, 200]

    def test_it_leaves_a_little_before_the_words(self):
        got = m.cues({1: [(None, self.BOX), ('Nothing goes', self.OTHER)], 2: [(None, None)]}, self.LINES, 1, 2, [], 0, 8)
        self.assertEqual([b for _, b in got], [self.BOX, self.OTHER, None])
        self.assertEqual((got[0][0], got[2][0]), (0.0, 4.25))
        self.assertTrue(1.5 < got[1][0] < 2.5, got)

    def test_words_that_are_not_said_are_refused(self):
        with self.assertRaisesRegex(m.Refused, 'looks for "the boss"'):
            m.cues({2: [('the boss', self.BOX)]}, self.LINES, 1, 2, [], 0, 8)

    def test_a_clip_that_starts_without_a_place_shows_everything_first(self):
        self.assertEqual(m.cues({2: [(None, self.BOX)]}, self.LINES, 1, 2, [], 0, 8), [(0.0, None), (4.25, self.BOX)])

    def test_the_view_stays_on_the_picture_and_not_too_close(self):
        canvas = 1844
        for box in ([0, 0, 50, 20], [1900, 1060, 20, 20], [0, 0, 1920, 1080]):
            x, y, w = m.view(box, 1920, 1080, canvas)
            tall = w * m.WIN_H / m.WIN_W
            self.assertGreaterEqual(w, m.CLOSEST)
            self.assertTrue(x - w / 2 >= 0 and x + w / 2 <= 1920 and y - tall / 2 >= -1 and y + tall / 2 <= canvas + 1, box)

    def test_focus_files(self):
        def read(**change):
            with tempfile.TemporaryDirectory() as d:
                p = Path(d, 'f.json')
                p.write_text(json.dumps({'kind': 'growthdesk-focus', 'format': 1, 'focus': [{'sentence': 1, 'box': self.BOX}], **change}), encoding='utf-8')
                return m.read_focus(p, 2)
        self.assertEqual(read(), {1: [(None, self.BOX)]})
        for change in ({'kind': 'x'}, {'format': 2}, {'focus': []}, {'focus': [{'sentence': 3, 'box': self.BOX}]}, {'focus': [{'sentence': 1, 'box': [1, 2, 3]}]}, {'focus': [{'sentence': 1, 'box': [1, 2, 0, 4]}]}):
            with self.subTest(change=str(change)[:60]), self.assertRaises(m.Refused):
                read(**change)

    def test_the_focus_file_of_the_walkthrough_can_be_read(self):
        self.assertIn(8, m.read_focus(Path(__file__).resolve().parent / 'focus' / 'growthdesk-phase3.json', 37))


class CutLists(unittest.TestCase):
    CLIP = {'name': '01-a', 'from': 1, 'to': 1, 'title': 'T', 'hook': 'H', 'caption': 'C', 'hashtags': '#x'}

    def read(self, **change):
        with tempfile.TemporaryDirectory() as d:
            p = Path(d, 'c.json')
            p.write_text(json.dumps({'kind': 'growthdesk-cutlist', 'format': 1, 'video': 'V', 'seconds': 30, 'sentences': [{'start': 1.0, 'end': 20.0, 'text': 'S.'}], 'clips': [self.CLIP], **change}), encoding='utf-8-sig')
            return m.read_cutlist(p)

    def test_a_good_one_is_read(self):
        self.assertEqual(len(self.read()['clips']), 1)

    def test_bad_ones_are_refused(self):
        for change in ({'kind': 'x'}, {'format': 2}, {'clips': []}, {'clips': [{**self.CLIP, 'name': '../../x'}]}, {'clips': [{**self.CLIP, 'to': 2}]}, {'clips': [{**self.CLIP, 'from': 0}]},
                       {'sentences': []}, {'sentences': [{'start': 2, 'end': 1, 'text': 'S.'}]}, {'sentences': ['S.']}):
            with self.subTest(change=str(change)[:60]), self.assertRaises(m.Refused):
                self.read(**change)


@unittest.skipUnless(shutil.which('ffmpeg') and shutil.which('ffprobe'), 'ffmpeg is not here')
class RealCut(unittest.TestCase):
    """A 40-second test video: a tone with a pause of half a second every 10 seconds."""

    @classmethod
    def setUpClass(cls):
        cls.dir = tempfile.TemporaryDirectory(prefix="clip test's ")       # a space and a quote, as in real folders
        cls.video = Path(cls.dir.name, 'long.mp4')
        subprocess.run(['ffmpeg', '-v', 'error', '-y', '-f', 'lavfi', '-i', 'testsrc2=size=1280x720:rate=25:duration=40', '-f', 'lavfi', '-i',
                        "aevalsrc='0.1*sin(2*PI*300*t)*gte(mod(t,10),0.5)':s=48000:d=40", '-c:v', 'libx264', '-preset', 'ultrafast', '-c:a', 'aac', '-shortest', str(cls.video)], check=True)
        sentences = [{'start': 0.6, 'end': 10.4, 'text': 'This is the introduction.'}, {'start': 10.4, 'end': 19.7, 'text': 'Orders take the first lot.'},
                     {'start': 19.7, 'end': 29.6, 'text': 'Only 14 days are left now.'}, {'start': 29.6, 'end': 39.9, 'text': 'These are the last words.'}]
        clips = [{'name': '01-lots', 'from': 2, 'to': 3, 'title': 'Lots', 'hook': 'Which lot goes first?', 'caption': 'Café lots.', 'hashtags': '#lots'}]
        cls.cutlist = Path(cls.dir.name, 'cut.json')
        cls.cutlist.write_text(json.dumps({'kind': 'growthdesk-cutlist', 'format': 1, 'video': 'Long', 'seconds': 40, 'sentences': sentences, 'clips': clips}), encoding='utf-8')

    @classmethod
    def tearDownClass(cls):
        cls.dir.cleanup()

    def cut(self, *more):
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            code = m.main(['--video', str(self.video), '--cutlist', str(self.cutlist), *more])
        return code, out.getvalue()

    def test_a_clip_is_upright_on_the_pauses_loud_enough_and_has_its_text(self):
        code, said = self.cut()
        self.assertEqual(code, 0, said)
        self.assertIn('10.35 to 30.30 s', said)                              # the pauses are at 10.0 to 10.5 and 30.0 to 30.5
        p = m.probe(Path(self.dir.name, 'clips', '01-lots.mp4'))
        self.assertEqual((p['width'], p['height'], round(p['fps'])), (1080, 1920, 30))
        self.assertAlmostEqual(p['seconds'], 19.95 + m.END_CARD, delta=0.2)
        self.assertIn('Café lots.\n\n#lots', Path(self.dir.name, 'clips', '01-lots.txt').read_text(encoding='utf-8'))
        self.assertEqual(sorted(x.name for x in Path(self.dir.name, 'clips').iterdir()), ['01-lots.mp4', '01-lots.txt'])

    def test_cropped_without_an_end_card(self):
        out = Path(self.dir.name, 'crop')
        code, said = self.cut('--style', 'crop', '--x', '1', '--no-end-card', '--out', str(out))
        self.assertEqual(code, 0, said)
        self.assertAlmostEqual(m.probe(out / '01-lots.mp4')['seconds'], 19.95, delta=0.2)

    def test_with_a_camera(self):
        focus = Path(self.dir.name, 'focus.json')
        focus.write_text(json.dumps({'kind': 'growthdesk-focus', 'format': 1, 'focus': [{'sentence': 2, 'box': [100, 100, 300, 150]}, {'sentence': 3, 'at': '14 days', 'box': [800, 400, 300, 150]}]}), encoding='utf-8')
        out = Path(self.dir.name, 'camera')
        code, said = self.cut('--focus', str(focus), '--out', str(out))
        self.assertEqual(code, 0, said)
        p = m.probe(out / '01-lots.mp4')
        self.assertEqual((p['width'], p['height']), (1080, 1920))
        self.assertAlmostEqual(p['seconds'], 19.95 + m.END_CARD, delta=0.2)

    def test_the_wrong_video_and_a_missing_one_are_refused(self):
        short = Path(self.dir.name, 'short.mp4')
        subprocess.run(['ffmpeg', '-v', 'error', '-y', '-i', str(self.video), '-t', '5', '-c', 'copy', str(short)], check=True)
        for path, why in ((short, 'Is it the right file?'), (Path(self.dir.name, 'none.mp4'), 'was not found')):
            code, said = self.cut('--video', str(path))
            self.assertEqual(code, 2)
            self.assertIn(why, said)
        self.assertEqual(self.cut('--only', '7')[0], 2)


if __name__ == '__main__':
    unittest.main()
