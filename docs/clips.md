# Short clips from a long video

A long video becomes three to five upright clips. The AI reads the subtitles and chooses the moments, a person approves them, and a script on
someone's computer cuts them. GrowthDesk never sees the video and posts nothing.
Why it is built this way: [ADR 0017](adr/0017-clips-are-chosen-here-and-cut-on-the-pc.md).

```
.srt or .vtt ─▶ whole sentences ─▶ AI chooses ─▶ fixed rules ─▶ checker ─▶ DRAFT ─▶ approve ─▶ cut list ─▶ make_clips.py ─▶ MP4 files
                                       ▲              │ once more   │                             the long video ─────┘
                                       └──────────────┘             └─▶ HELD, with the reason
```

## 1. In GrowthDesk: Content › Short clips

1. **Add a video:** a name and its subtitles, in English, with full stops. Automatic captions without punctuation are refused, because nobody
   can tell where a sentence ends. Up to 3 hours and 1,500 sentences.
2. **Read the picks.** Each shows the words on the picture (the hook), what is said, the caption and the hashtags.
3. **Edit, approve or skip.** "Choose again" replaces only the AI's untouched drafts.
4. **Download the cut list** with the approved clips.

A clip is Draft, Approved, Posted or Skipped, with the same rules as a post ([content.md](content.md)): an edit takes the approval away, a held clip can't be
approved, and a change made from an old page is refused. With AI off, a person chooses the first and last sentence.

## 2. What is checked

| | The AI's clips | A person's clips |
| --- | --- | --- |
| Whole sentences, 15 to 60 seconds | yes | yes |
| No overlap with another clip | yes | no |
| Doesn't start with "and", "it", "this", "next" … | yes | no |
| Links, promises, gaps such as `[name]` | yes | no |
| Figures that aren't said in the clip | yes | no |
| The second model compares the words with what is said in the clip | yes | no |

A nearly right cut is repaired by the rules, because the AI counts seconds badly: a first sentence that starts with "next" goes, a clip that is too
long loses its end, one that is too short gets a neighbour from the same passage. The AI gets one more try for the other bad cuts, for a hook that only
repeats the first sentence, and when there are fewer clips than one for each full minute (up to three). After that a bad cut is dropped, a plain hook
is accepted, and bad words are held. The AI gets the business's name and trade, the
video's name and the transcript, so don't use a recorded customer call. One or two calls for the choice and one or two for each clip, under
the hourly cap `Ai:MaxMessageCallsPerHour`. The page shows the cost of choosing; the checker's isn't in it.

## 3. On the PC: the clip maker

Needs Python 3.9 or later and ffmpeg (`ffmpeg -version` must work).

```powershell
python scripts\clips\make_clips.py --video "D:\videos\walkthrough.mp4" --cutlist "$HOME\Downloads\walkthrough-cutlist.json"
```

Each clip becomes an MP4 (1080 × 1920, 30 frames a second) and a text file with its title, caption and hashtags, in a folder `clips` next to
the cut list. A file with the same name is replaced.

| Option | |
| --- | --- |
| `--focus FILE` | a camera that follows the voice: see below. Best for slides and screens |
| `--style blur` (default) | the whole picture over a blurred copy of itself: for slides and screens |
| `--style crop --x 0.5` | a full-height part of the picture; `--x` from 0 (left) to 1 (right): for one person |
| `--only 1 3` | only these clips |
| `--channel "@name"` | a second line on the end card |
| `--no-end-card` | without "Subscribe for more" at the end (2.5 seconds) |
| `--out FOLDER` | another folder |

**The camera (our format for slides and screens, chosen on 30 Dec 2026).** A still slide under a voice is dull. With a focus file the camera moves to the part of the picture that is being talked about, the rest gets
darker and a yellow line jumps around it. The file lists places: the number of the sentence (as on the page), the words at which the camera arrives (left out: the
start of the sentence), and the box in pixels of the long video, `[left, top, width, height]`. Without a box the whole picture is shown.

```json
{ "kind": "growthdesk-focus", "format": 1, "video": "walkthrough.mp4",
  "focus": [ { "sentence": 7, "box": [1260, 400, 565, 160] },
             { "sentence": 8, "at": "before a person", "box": [1260, 760, 565, 160] } ] }
```

`scripts/clips/focus/growthdesk-phase3.json` is the one for the Phase 3 walkthrough (sentences 5 to 12 and 19 to 21). Two places closer together than 0.8 seconds become one. A clip without places in the
file is made with `--style`. A clip with the camera takes a few times its own length to make.

**The cuts.** Subtitle times are often estimates, and a comma makes a pause too, so the nearest pause can be the wrong one. The script lines up
the whole transcript with all pauses in the sound: near the subtitle times, with as much speech between two of them as the words need. If it finds
no pause at a cut, as with music under the voice, it uses the subtitle time and says `CHECK`.

**The check.** Every finished file is opened again: size, frames, length, loudness (−14 LUFS), peak and black frames. `CHECK` instead of `OK`
says what to look at. It can't hear whether a clip makes sense, so watch each one to the end.

## 4. Who may do what

Members read and may download the cut list. Managers add, choose, edit, approve and remove. Claude's connector can't change anything here.

## Endpoints and files

| Endpoint | Who |
| --- | --- |
| `GET /api/crm/w/{ws}/content/videos`, `GET …/videos/{id}`, `GET …/videos/{id}/cutlist` | members |
| `POST …/content/videos`, `DELETE …/videos/{id}`, `POST …/videos/{id}/pick`, `POST …/videos/{id}/clips` | managers |
| `PUT …/content/clips/{id}`, `POST …/content/clips/{id}/approve`, `posted`, `skip`, `reopen` | managers |

`Content/ClipRules.cs` (no database), `ClipPicker.cs` (prompts, tries, checker), `ClipService.cs` (states), `ContentWorker.cs` (the calendar's
worker does this too). `scripts/clips/test_make_clips.py` cuts a small test video; run it with `python -m unittest discover -s scripts/clips`.

## Good to know

- English only. Arabic captions need another font and a reader who can check them.
- The captions use Arial. The word that is being said is yellow. Its time comes from the pauses at the commas and from
  counting syllables, so it can be a moment early or late.
- A focus file is written by hand, by looking at the picture. The AI doesn't see the video.
- The two new prompts are not in the evaluation set of Day 29, and the clip maker's tests don't run in CI.
