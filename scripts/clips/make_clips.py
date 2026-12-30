#!/usr/bin/env python3
"""Day 34: cuts the approved clips of a GrowthDesk cut list out of a long video. See docs/clips.md.

  python make_clips.py --video "C:\\path\\to\\video.mp4" --cutlist "C:\\path\\to\\name-cutlist.json" [--focus "C:\\path\\to\\name-focus.json"]

Makes one upright MP4 (1080 x 1920) and one text file (title, caption, hashtags) for each clip, in a folder "clips" next to the cut list.
Needs Python 3.9 or later, and ffmpeg and ffprobe on PATH. Nothing is uploaded, and the long video is only read.
"""
import argparse, bisect, json, re, subprocess, sys, tempfile
from pathlib import Path

W, H, FPS = 1080, 1920, 30
SNAP = 2.0             # a sentence's end moves at most this far to reach a pause
LEAD, TAIL = 0.15, 0.30  # silence kept before the first and after the last word
END_CARD = 2.5         # seconds
LOUDNESS = -14.0       # LUFS
FONT = 'Arial'
# with --focus: the window that the camera shows, on the upright picture
WIN_X, WIN_Y, WIN_W, WIN_H = 30, 340, 1020, 980
MOVE = 0.5             # seconds that the camera needs to the next place
CLOSEST = 620          # the camera shows at least this many pixels of a 1920 wide video, or the picture gets soft
NAVY, INDIGO = '2B1712', 'C84B3B'    # BGR, as ASS wants it
YELLOW, WHITE = r'{\c&H32C8F2&}', r'{\c&HFFFFFF&}'


class Refused(Exception):
    """Something the person has to put right. Shown without a traceback."""


def run(cmd, cwd=None):
    try:
        r = subprocess.run([str(c) for c in cmd], capture_output=True, text=True, encoding='utf-8', errors='replace', cwd=cwd)
    except FileNotFoundError:
        raise Refused(f'{cmd[0]} was not found. Install ffmpeg and make sure that "{cmd[0]} -version" works in this window.')
    if r.returncode != 0:
        raise Refused(f'{cmd[0]} failed:\n{r.stderr[-1500:]}')
    return r


# ---- the cut list ----

def read_cutlist(path):
    try:
        data = json.loads(Path(path).read_text(encoding='utf-8-sig'))
    except (OSError, ValueError) as e:
        raise Refused(f'The cut list cannot be read: {e}')
    if not isinstance(data, dict) or data.get('kind') != 'growthdesk-cutlist':
        raise Refused('This is not a GrowthDesk cut list. Download it from Content > Short clips.')
    if data.get('format') != 1:
        raise Refused('This cut list is for another version of the clip maker.')
    if not data.get('clips'):
        raise Refused('The cut list has no clips.')
    lines = data.get('sentences')
    if not isinstance(lines, list) or not lines or not all(
            isinstance(l, dict) and isinstance(l.get('text'), str) and isinstance(l.get('start'), (int, float)) and isinstance(l.get('end'), (int, float)) and 0 <= l['start'] < l['end'] for l in lines):
        raise Refused('The cut list has sentences without words or times.')
    for c in data['clips']:
        if not re.fullmatch(r'[a-z0-9-]{1,60}', str(c.get('name', ''))):     # it becomes a file name
            raise Refused(f'A clip has a name that cannot be a file name: {c.get("name")!r}')
        if not (isinstance(c.get('from'), int) and isinstance(c.get('to'), int) and 1 <= c['from'] <= c['to'] <= len(lines)):
            raise Refused(f'{c["name"]} names sentences that do not exist.')
    return data


# ---- cuts on real pauses ----

def silences(log):
    """silencedetect's output as [(start, end)]; the last one may still be open."""
    out, start = [], None
    for m in re.finditer(r'silence_(start|end): (-?[\d.]+)', log):
        if m[1] == 'start':
            start = float(m[2])
        elif start is not None:
            out.append((start, float(m[2])))
            start = None
    if start is not None:
        out.append((start, float('inf')))
    return out


def align(sentences, pauses, seconds):
    """Where each sentence really starts and ends: [{'start', 'end', 'text', 'before', 'after'}], where before and after say whether a pause was found.

    Subtitle times are often estimates, and a comma makes a pause too, so the nearest pause can be the wrong one. This looks at the
    whole video and chooses the row of pauses that fits best: near the subtitle times, with a stretch of speech between two of them that
    is as long as the words of that sentence need, and long pauses rather than short ones. Where no pause fits, the subtitle time stays.
    """
    n = len(sentences)
    pauses = [(a, min(b, seconds)) for a, b in pauses if a < seconds]
    quiet = lambda a, b: sum(max(0, min(b, y) - max(a, x)) for x, y in near(a, b))   # silence between a and b
    begins = [x for x, _ in pauses]

    def near(a, b):
        i = max(0, bisect.bisect_right(begins, a) - 1)
        while i < len(pauses) and pauses[i][0] < b:
            yield pauses[i]
            i += 1

    guess = [(sentences[0]['start'],) * 2] + [(sentences[i - 1]['end'], max(sentences[i - 1]['end'], sentences[i]['start'])) for i in range(1, n)] + [(sentences[-1]['end'],) * 2]
    need = [max(1, sum(syllables(w) for w in s['text'].split())) for s in sentences]
    said = sum(max(0.1, s['end'] - s['start'] - quiet(s['start'], s['end'])) for s in sentences)
    rate = said / sum(need)                                       # seconds of speech for one syllable

    def options(i):
        a, b = guess[i]
        yield a, b, 2.5, False                                    # no pause: the subtitle time, at a price
        for x, y in near(a - SNAP - 2, b + SNAP + 2):
            # the distance between the two gaps; 0 when they touch
            d = min(abs(y - b), abs(x - a), abs((x + y - a - b) / 2))
            if d <= SNAP:
                yield x, y, (d / 0.8) ** 2 - 3 * min(y - x, 0.7), True

    best = [(cost, None, (a, b, real)) for a, b, cost, real in options(0)]
    rows = [best]
    for i in range(1, n + 1):
        row = []
        for a, b, cost, real in options(i):
            top = None
            for k, (before, _, (_, start, _)) in enumerate(rows[-1]):
                if a <= start + 0.05:
                    continue
                want = need[i - 1] * rate
                total = before + ((a - start - quiet(start, a) - want) / (0.3 + 0.2 * want)) ** 2
                if top is None or total < top[0]:
                    top = (total, k)
            if top:
                row.append((top[0] + cost, top[1], (a, b, real)))
        if not row:                                               # subtitles that overlap: take them as they are
            return [{**s, 'before': False, 'after': False} for s in sentences]
        rows.append(row)
    k = min(range(len(rows[-1])), key=lambda k: rows[-1][k][0])
    marks = []
    for row in reversed(rows):
        marks.append(row[k][2])
        k = row[k][1]
    marks.reverse()
    return [{'start': marks[i][1], 'end': marks[i + 1][0], 'text': s['text'], 'before': marks[i][2], 'after': marks[i + 1][2]} for i, s in enumerate(sentences)]


def edges(lines, first, last, seconds):
    """The cut: a little silence before the first word and after the last one, but nothing of the sentences next to them."""
    a, b = lines[first - 1], lines[last - 1]
    floor = lines[first - 2]['end'] if first > 1 else 0.0
    roof = lines[last]['start'] if last < len(lines) else seconds
    return round(max(floor, a['start'] - LEAD, 0.0), 3), round(min(max(roof, b['end']), b['end'] + TAIL, seconds), 3)


# ---- captions: 2 to 5 words at a time, and the one that is being said is yellow ----

def syllables(word):
    w = re.sub(r'[^a-z]', '', word.lower())
    if not w:
        return max(1, len(re.sub(r'\W', '', word)))     # digits are said one by one, more or less
    n = len(re.findall(r'[aeiouy]+', w))
    return max(1, n - 1 if w.endswith('e') and n > 1 and not w.endswith('le') else n)


def chunks(words, most=5):
    out, cur = [], []
    for w in words:
        cur.append(w)
        if len(cur) == most or (len(cur) >= 2 and re.search(r'[.,!?;:]$', w)):
            out.append(cur)
            cur = []
    if cur:
        if out and len(cur) == 1 and len(out[-1]) < most:
            out[-1] += cur
        else:
            out.append(cur)
    return out


def clean(text):
    """ASS gives { } and \\ a meaning."""
    return re.sub(r'\s+', ' ', text.replace('\\', '/').replace('{', '(').replace('}', ')')).strip()


def stamp(t):
    c = max(0, round(t * 100))
    return f'{c // 360000}:{c // 6000 % 60:02d}:{c // 100 % 60:02d}.{c % 100:02d}'


def word_times(sentence, pauses):
    """[(word, start, end)]. The pauses inside a sentence belong to its commas; between them the words share the time by syllables."""
    words = clean(sentence['text']).split()
    a, b = sentence['start'], sentence['end']
    breaks = [i + 1 for i, w in enumerate(words[:-1]) if re.search(r'[,;:]["\u201d\u2019)]*$', w)]
    inner = [(x, y) for x, y in pauses if x > a + 0.05 and y < b - 0.05]
    if len(inner) == len(breaks):
        parts = list(zip([0, *breaks], [*breaks, len(words)], [a, *(y for _, y in inner)], [*(x for x, _ in inner), b]))
    else:
        parts = [(0, len(words), a, b)]
    out = []
    for i, j, t0, t1 in parts:
        total, said = sum(syllables(w) for w in words[i:j]), 0
        for w in words[i:j]:
            n = syllables(w)
            out.append((w, t0 + (t1 - t0) * said / total, t0 + (t1 - t0) * (said + n) / total))
            said += n
    return out


def ass_file(width, height, styles, events):
    """styles: (name, size, alignment, outline)."""
    rows = [f'Style: {n},{FONT},{size},&H00FFFFFF,&H00FFFFFF,&H001A1E2B,&H90000000,1,0,0,0,100,100,0,0,1,{edge},{edge // 2},{al},70,70,0,1' for n, size, al, edge in styles]
    return f"""[Script Info]
ScriptType: v4.00+
PlayResX: {width}
PlayResY: {height}
WrapStyle: 0
ScaledBorderAndShadow: yes

[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
""" + '\n'.join(rows) + """

[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
""" + '\n'.join(events) + '\n'


def event(layer, a, b, style, text):
    return f'Dialogue: {layer},{stamp(a)},{stamp(b)},{style},,0,0,0,,{text}'


def rounded(x0, y0, x1, y1, r):
    """The outline of a box with round corners, in ASS drawing commands."""
    k = r * 0.45
    n = lambda *v: ' '.join(f'{q:.0f}' for q in v)
    return (f'm {n(x0 + r, y0)} l {n(x1 - r, y0)} b {n(x1 - k, y0, x1, y0 + k, x1, y0 + r)} l {n(x1, y1 - r)} b {n(x1, y1 - k, x1 - k, y1, x1 - r, y1)} '
            f'l {n(x0 + r, y1)} b {n(x0 + k, y1, x0, y1 - k, x0, y1 - r)} l {n(x0, y0 + r)} b {n(x0, y0 + k, x0 + k, y0, x0 + r, y0)}')


def subtitles(hook, sentences, start, length, style, channel, end_card, pauses=()):
    """The ASS file: the hook at the top, the spoken words below the picture, and the end card. start: where the clip begins in the video."""
    hook_y, words_y = {'blur': (330, 1440), 'crop': (300, 1500), 'focus': (185, 1455)}[style]
    ev = [event(5, 0, length, 'Hook', f'{{\\pos({W // 2},{hook_y})\\fscx70\\fscy70\\t(0,160,\\fscx106\\fscy106)\\t(160,260,\\fscx100\\fscy100)}}{clean(hook)}')]
    for s in sentences:
        timed = word_times(s, pauses)
        at = 0
        for j, ch in enumerate(chunks([w for w, _, _ in timed])):
            part = timed[at:at + len(ch)]
            at += len(ch)
            until = timed[at][1] if at < len(timed) else part[-1][2] + 0.15       # it stays until the next words come
            for i, (_, a, _) in enumerate(part):          # one event for each word: the one that is being said is yellow
                b = part[i + 1][1] if i + 1 < len(part) else until
                a, b = max(0, a - start), min(length, b - start)
                if b <= a:
                    continue
                pop = '\\fscx88\\fscy88\\t(0,90,\\fscx100\\fscy100)' if i == 0 else ''
                text = ' '.join(YELLOW + w + WHITE if k == i else w for k, (w, _, _) in enumerate(part))
                ev.append(event(5, a, b, 'Say', f'{{\\pos({W // 2},{words_y}){pop}}}{text}'))
    if style == 'focus':
        ev += decoration(length)
    if end_card:
        t0, t1 = length, length + END_CARD + 0.1
        ev.append(event(8, t0, t1, 'End', f'{{\\pos(0,0)\\an7\\1c&H{NAVY}&\\p1}}m 0 0 l {W} 0 {W} {H} 0 {H}{{\\p0}}'))
        ev.append(event(9, t0, t1, 'End', f'{{\\pos({W // 2},{H // 2 - 60})\\fscx70\\fscy70\\t(0,180,\\fscx106\\fscy106)\\t(180,280,\\fscx100\\fscy100)}}{YELLOW}Subscribe{WHITE} for more'))
        if channel:
            ev.append(event(9, t0 + 0.3, t1, 'End', f'{{\\pos({W // 2},{H // 2 + 80})\\fs56\\fad(200,0)}}{clean(channel)}'))
    return ass_file(W, H, [('Hook', 84, 5, 6), ('Say', 84 if style == 'focus' else 76, 5, 6), ('End', 96, 5, 0)], ev)


def decoration(length):
    """Around the camera window: a frame, and a bar that shows how far the clip is."""
    x0, y0, x1, y1 = WIN_X, WIN_Y, WIN_X + WIN_W, WIN_Y + WIN_H
    base = '\\pos(0,0)\\an7\\bord0\\shad0'
    out = []
    out.append(event(3, 0, length, 'End', f'{{\\pos(0,0)\\an7\\shad0\\1a&HFF&\\bord5\\3c&H{INDIGO}&\\p1}}m {x0} {y0} l {x1} {y0} {x1} {y1} {x0} {y1}{{\\p0}}'))
    top = y1 + 26
    out.append(event(2, 0, length, 'End', f'{{{base}\\1c&H4A322B&\\p1}}{rounded(x0, top, x1, top + 10, 5)}{{\\p0}}'))
    out.append(event(3, 0, length, 'End', f'{{{base}\\1c&H32C8F2&\\clip({x0},{top},{x0},{top + 10})\\t(0,{length * 1000:.0f},\\clip({x0},{top},{x1},{top + 10}))\\p1}}{rounded(x0, top, x1, top + 10, 5)}{{\\p0}}'))
    return out


# ---- the camera: where the picture goes while something is said ----

def read_focus(path, count):
    """{sentence number: [(words or None, box or None)]}. The boxes are pixels of the long video: left, top, width, height."""
    try:
        data = json.loads(Path(path).read_text(encoding='utf-8-sig'))
    except (OSError, ValueError) as e:
        raise Refused(f'The focus file cannot be read: {e}')
    if not isinstance(data, dict) or data.get('kind') != 'growthdesk-focus' or data.get('format') != 1:
        raise Refused('This is not a focus file for this version of the clip maker.')
    out = {}
    for f in data.get('focus') or []:
        n, words, box = f.get('sentence'), f.get('at'), f.get('box')
        if not (isinstance(n, int) and 1 <= n <= count):
            raise Refused(f'The focus file names sentence {n!r}; the video has {count}.')
        if box is not None and not (isinstance(box, list) and len(box) == 4 and all(isinstance(v, (int, float)) for v in box) and box[2] > 0 and box[3] > 0):
            raise Refused(f'The focus file has a box for sentence {n} that is not [left, top, width, height].')
        out.setdefault(n, []).append((words, box))
    if not out:
        raise Refused('The focus file is empty.')
    return out


def plain(word):
    return re.sub(r"[^\w'-]", '', word.lower().replace('\u2019', "'"))


def cues(focus, lines, first, last, pauses, start, length):
    """[(seconds into the clip, box or None)] in order: when the camera leaves for each place."""
    out = []
    for n in range(first, last + 1):
        timed = word_times(lines[n - 1], pauses)
        said = [plain(w) for w, _, _ in timed]
        for words, box in focus.get(n, []):
            at = 0
            if words:
                look = [plain(w) for w in words.split()]
                at = next((i for i in range(len(said) - len(look) + 1) if said[i:i + len(look)] == look), None)
                if at is None:
                    raise Refused(f'The focus file looks for "{words}" in sentence {n}, which says: {lines[n - 1]["text"]}')
            out.append((max(0.0, timed[at][1] - start - 0.25), box))          # a little before the words, so that the eye is there in time
    out.sort(key=lambda c: c[0])
    if not out or out[0][0] > 0.6:
        out.insert(0, (0.0, None))
    out[0] = (0.0, out[0][1])
    kept = []
    for t, box in out:
        if kept and t - kept[-1][0] < MOVE + 0.3:         # two places at nearly the same time: the later one counts
            kept[-1] = (kept[-1][0], box)
        elif t < length - 0.5:
            kept.append((t, box))
    return kept


def view(box, width, height, canvas):
    """The middle and the width of what the camera shows for a box, on the padded canvas."""
    pad = (canvas - height) / 2
    if box is None:
        return width / 2, canvas / 2, float(width)
    x, y, w, h = box
    show = min(width, max(w * 1.16, h * 1.5 * WIN_W / WIN_H, CLOSEST * width / 1920))
    tall = show * WIN_H / WIN_W
    keep = lambda v, half, most: min(max(v, half), most - half)
    return keep(x + w / 2, show / 2, width), keep(y + h / 2 + pad, tall / 2, canvas), show


def camera(places, width, height, canvas, length):
    """The perspective filter's expressions: ease to a place, then a slow push towards it."""
    keys = []            # (frame, middle x, middle y, width, how to get there)
    for i, (t, box) in enumerate(places):
        cx, cy, w = view(box, width, height, canvas)
        end = places[i + 1][0] if i + 1 < len(places) else length + END_CARD
        if i == 0:
            keys.append((0, cx, cy, min(width, w * 1.25), 'hold'))
            keep = min(width, w * 1.25) / 2
            keys[0] = (0, min(max(cx, keep), width - keep), cy, keep * 2, 'hold')
        keys.append((round((t + MOVE) * FPS), cx, cy, w, 'ease'))
        keys.append((max(round(end * FPS), round((t + MOVE) * FPS) + 1), cx, cy, w * 0.95, 'line'))

    def curve(k):
        out = f'{keys[-1][k]:.2f}'
        for a, b in reversed(list(zip(keys, keys[1:]))):
            t = f'(in-{a[0]})/{b[0] - a[0]}'
            step = f'(3-2*{t})*pow({t},2)' if b[4] == 'ease' else t
            out = f'if(lt(in,{b[0]}),{a[k]:.2f}+({b[k] - a[k]:.2f})*{step},{out})'
        return out

    x, y, w = curve(1), curve(2), curve(3)
    half, tall = f'({w})/2', f'({w})*{WIN_H / WIN_W / 2:.5f}'
    edges = {'x0': f'{x}-{half}', 'y0': f'{y}-{tall}', 'x1': f'{x}+{half}', 'y1': f'{y}-{tall}', 'x2': f'{x}-{half}', 'y2': f'{y}+{tall}', 'x3': f'{x}+{half}', 'y3': f'{y}+{tall}'}
    return 'perspective=' + ':'.join(f"{k}='{v}'" for k, v in edges.items()) + ':interpolation=cubic:sense=source:eval=frame'


def spotlights(places, width, height, canvas, length):
    """Drawn on the long video's picture, under the camera: everything but the box gets darker, and a yellow line jumps around it."""
    pad, ev = (canvas - height) / 2, []
    unit = width / 1920
    dark = f'\\pos(0,0)\\an7\\bord0\\shad0\\1c&H{NAVY}&\\1a&H96&'
    everything = f'\\p1}}m 0 0 l {width} 0 {width} {canvas} 0 {canvas}{{\\p0}}'
    for i, (t, box) in enumerate(places):
        a, b = t + (MOVE * 0.6 if i else 0), places[i + 1][0] if i + 1 < len(places) else length
        if i and (box or places[i - 1][1]):
            ev.append(event(1, t, a, 'End', f'{{{dark}{everything}'))       # it stays dark on the way, or the picture would flash
        if box is None:
            continue
        x, y, w, h = box
        g = 8 * unit
        x0, y0, x1, y1 = x - g, y - g + pad, x + w + g, y + h + g + pad
        ev.append(event(1, a, b, 'End', f'{{{dark}\\iclip({rounded(x0, y0, x1, y1, 16 * unit)}){everything}'))
        size = f'{{\\pos({(x0 + x1) / 2:.0f},{(y0 + y1) / 2:.0f})\\an5\\shad0\\1a&HFF&\\3c&H00B4FF&\\bord{7 * unit:.1f}\\fscx112\\fscy112\\t(0,200,\\fscx98\\fscy98)\\t(200,300,\\fscx100\\fscy100)\\p1}}'
        ev.append(event(2, a, b, 'End', size + rounded(0, 0, x1 - x0, y1 - y0, 16 * unit) + '{\\p0}'))
    return ass_file(width, canvas, [('End', 40, 7, 0)], ev)


def edge_colour(video, at):
    """The colour of the video's top left corner, to go on with above and below the picture."""
    try:
        raw = subprocess.run(['ffmpeg', '-v', 'error', '-ss', f'{at:.2f}', '-i', str(video), '-frames:v', '1', '-vf', 'crop=8:8:0:0,scale=1:1', '-f', 'rawvideo', '-pix_fmt', 'rgb24', '-'], capture_output=True).stdout
        return '0x' + raw[:3].hex() if len(raw) >= 3 else 'black'
    except OSError:
        return 'black'


# ---- making and checking ----

def probe(path):
    p = json.loads(run(['ffprobe', '-v', 'error', '-show_entries', 'stream=codec_type,width,height,r_frame_rate:format=duration', '-of', 'json', path]).stdout)
    video = next((s for s in p['streams'] if s['codec_type'] == 'video'), None)
    if video is None:
        raise Refused(f'{Path(path).name} has no picture.')
    a, b = video['r_frame_rate'].split('/')
    return {'width': video['width'], 'height': video['height'], 'fps': int(a) / int(b), 'seconds': float(p['format']['duration']),
            'sound': any(s['codec_type'] == 'audio' for s in p['streams'])}


def loudness(args):
    log = run(['ffmpeg', '-hide_banner', '-nostats', *args, '-af', 'ebur128=peak=true', '-vn', '-f', 'null', '-']).stderr
    return float(re.findall(r'I:\s+(-?[\d.]+) LUFS', log)[-1]), float(re.findall(r'Peak:\s+(-?[\d.]+|-inf) dBFS', log)[-1])


def picture(style, x):
    if style == 'crop':
        return f"crop='min(iw,ih*9/16)':ih:'(iw-ow)*{x}':0,scale={W}:{H}:flags=lanczos"
    return (f'split[a][b];[a]scale={W}:{H}:force_original_aspect_ratio=increase,crop={W}:{H},boxblur=30:3,eq=brightness=-0.18[bg];'
            f'[b]scale={W}:{H - 700}:force_original_aspect_ratio=decrease:flags=lanczos[fg];[bg][fg]overlay=(W-w)/2:(H-h)/2-60')


def make(clip, lines, pauses, focus, video, info, out, a):
    """One clip. Returns its path and what the check found."""
    start, end = edges(lines, clip['from'], clip['to'], info['seconds'])
    spoken = lines[clip['from'] - 1:clip['to']]
    length = round((end - start) * FPS) / FPS
    card = 0 if a.no_end_card else END_CARD
    source = ['-ss', f'{start:.3f}', '-t', f'{length:.3f}', '-i', video]
    level, _ = loudness(source)
    if level < -60:
        raise Refused(f'{clip["name"]}: there is no sound between {start:.1f} and {end:.1f} seconds.')
    path = out / f'{clip["name"]}.mp4'
    with tempfile.TemporaryDirectory() as tmp:
        # ffmpeg runs in that folder, because a Windows path inside a filter needs escaping that differs between versions
        style = 'focus' if focus else a.style
        Path(tmp, 'clip.ass').write_text(subtitles(clip['hook'], spoken, start, length, style, a.channel, bool(card), pauses), encoding='utf-8')
        if focus:
            width, height = info['width'], info['height']
            canvas = round(width * WIN_H / WIN_W / 2) * 2         # as high as the window needs when the camera shows the full width
            if canvas < height:
                raise Refused('--focus is for videos that are wider than high.')
            places = cues(focus, lines, clip['from'], clip['to'], pauses, start, length)
            Path(tmp, 'spots.ass').write_text(spotlights(places, width, height, canvas, length), encoding='utf-8')
            look = (f'fps={FPS},pad={width}:{canvas}:0:{(canvas - height) // 2}:{edge_colour(video, start + 0.2)},ass=spots.ass,format=yuv444p,{camera(places, width, height, canvas, length)},'
                    f'scale={WIN_W}:{WIN_H}:flags=lanczos[win];[1:v][win]overlay={WIN_X}:{WIN_Y}:shortest=1')
            # the background: navy with a soft light in two corners
            glow = lambda dark, light: f"{dark}+{light}*(exp(-(pow(X-{W},2)+pow(Y-150,2))/500000)+0.8*exp(-(pow(X,2)+pow(Y-{H - 250},2))/500000))"
            run(['ffmpeg', '-v', 'error', '-y', '-f', 'lavfi', '-i', f'color=black:s={W}x{H},format=gbrp,geq=r=\'{glow(18, 42)}\':g=\'{glow(23, 46)}\':b=\'{glow(43, 120)}\'', '-frames:v', '1', 'back.png'], cwd=tmp)
        else:
            look = picture(style, a.x)
        graph = (f'[0:v]{look},setsar=1,fps={FPS},tpad=stop_mode=clone:stop_duration={card},ass=clip.ass,format=yuv420p[v];'
                 f'[0:a]volume={LOUDNESS - level:.2f}dB,alimiter=limit=0.8:level=false,afade=t=in:d=0.05,afade=t=out:st={max(0, length - 0.15):.3f}:d=0.15,apad=pad_dur={card}[s]')
        half = path.with_suffix('.part.mp4').resolve()
        run(['ffmpeg', '-v', 'error', '-y', *source, *(['-loop', '1', '-framerate', str(FPS), '-i', 'back.png'] if focus else []), '-filter_complex', graph, '-map', '[v]', '-map', '[s]', '-t', f'{length + card:.3f}',
             '-c:v', 'libx264', '-preset', 'medium', '-crf', '19', '-c:a', 'aac', '-ar', '48000', '-ac', '2', '-b:a', '160k', '-movflags', '+faststart', half], cwd=tmp)
    half.replace(path)
    path.with_suffix('.txt').write_text(f'TITLE\n{clip["title"]}\n\nCAPTION\n{clip["caption"]}\n\n{clip["hashtags"]}\n', encoding='utf-8')
    return path, start, end, check(path, length + card) + ([] if spoken[0]['before'] and spoken[-1]['after'] else ['no pause was found at a cut: listen to the first and the last word'])


def check(path, seconds):
    """What is wrong with a finished file; [] when nothing is."""
    p, bad = probe(path), []
    if (p['width'], p['height']) != (W, H):
        bad.append(f'it is {p["width"]} x {p["height"]}')
    if round(p['fps']) != FPS:
        bad.append(f'it has {p["fps"]:.2f} frames a second')
    if abs(p['seconds'] - seconds) > 0.2:
        bad.append(f'it lasts {p["seconds"]:.2f} s instead of {seconds:.2f} s')
    level, peak = loudness(['-i', path])
    if abs(level - LOUDNESS) > 1.5:
        bad.append(f'its loudness is {level:.1f} LUFS instead of {LOUDNESS:.0f}')
    if peak > -0.8:
        bad.append(f'its peak is {peak:.1f} dB')
    if 'black_start' in run(['ffmpeg', '-hide_banner', '-nostats', '-i', path, '-vf', 'blackdetect=d=0.2:pix_th=0.03', '-an', '-f', 'null', '-']).stderr:
        bad.append('it has black frames')
    return bad


def main(argv=None):
    ap = argparse.ArgumentParser(description='Cuts the approved clips of a GrowthDesk cut list out of a long video.')
    ap.add_argument('--video', required=True, help='the long video')
    ap.add_argument('--cutlist', required=True, help='the .json file from Content > Short clips')
    ap.add_argument('--out', help='folder for the clips (default: "clips" next to the cut list)')
    ap.add_argument('--style', choices=['blur', 'crop'], default='blur', help='blur: the whole picture over a blurred copy (slides, screens). crop: a full-height part of it (one person)')
    ap.add_argument('--focus', help='a file that says which part of the picture belongs to which words: the camera goes there and lights it up')
    ap.add_argument('--x', type=float, default=0.5, help='for crop: 0 = left, 0.5 = middle, 1 = right')
    ap.add_argument('--only', type=int, nargs='+', metavar='N', help='only these clips, by their number')
    ap.add_argument('--channel', default='', help='a name for the end card, such as @my-channel')
    ap.add_argument('--no-end-card', action='store_true', help='without the "Subscribe for more" card at the end')
    a = ap.parse_args(argv)
    try:
        if not 0 <= a.x <= 1:
            raise Refused('--x is a number from 0 to 1.')
        data, video = read_cutlist(a.cutlist), Path(a.video).resolve()
        if not video.is_file():
            raise Refused(f'The video was not found: {video}')
        info = probe(video)
        if not info['sound']:
            raise Refused('The video has no sound.')
        if data['seconds'] > info['seconds'] + 2:
            raise Refused(f'The cut list is for a video of at least {data["seconds"]} seconds ("{data["video"]}"); this one lasts {info["seconds"]:.0f}. Is it the right file?')
        if info['seconds'] - data['seconds'] > 60:
            print(f'NOTE: the video goes on for {info["seconds"] - data["seconds"]:.0f} s after its last subtitle. Is it the right file?')
        clips = [(i, c) for i, c in enumerate(data['clips'], 1) if not a.only or i in a.only]
        if not clips:
            raise Refused(f'There are {len(data["clips"])} clips; --only names none of them.')
        out = Path(a.out) if a.out else Path(a.cutlist).resolve().parent / 'clips'
        out.mkdir(parents=True, exist_ok=True)
        print(f'{data["video"]}: {len(clips)} clip(s) to {out}')
        log = run(['ffmpeg', '-hide_banner', '-nostats', '-i', video, '-af', 'silencedetect=n=-35dB:d=0.12', '-vn', '-f', 'null', '-']).stderr
        pauses = silences(log)
        lines = align(data['sentences'], pauses, info['seconds'])
        focus = read_focus(a.focus, len(lines)) if a.focus else None
        wrong = 0
        for i, c in clips:
            path, start, end, bad = make(c, lines, pauses, focus if focus and any(n in focus for n in range(c['from'], c['to'] + 1)) else None, video, info, out, a)
            wrong += bool(bad)
            print(f'{"CHECK" if bad else "OK   "} {path.name}  {start:.2f} to {end:.2f} s' + ''.join(f'\n      {b}' for b in bad))
        print('Watch every clip to the end before you post it.' if not wrong else f'{wrong} clip(s) need a look: see above.')
        return 1 if wrong else 0
    except Refused as e:
        print(f'STOPPED: {e}', file=sys.stderr)
        return 2


if __name__ == '__main__':
    if hasattr(sys.stdout, 'reconfigure'):
        sys.stdout.reconfigure(errors='replace')     # a console that can't show a letter must not stop the work
    sys.exit(main())
