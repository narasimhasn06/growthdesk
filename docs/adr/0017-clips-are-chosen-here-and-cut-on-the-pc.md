# ADR 0017: Clips are chosen in GrowthDesk and cut on the PC

Date: 30 Dec 2026 (Day 34). Status: accepted.

## Context

Job posts ask for "long video to short clips". Two parts of that differ: choosing the moments needs an AI, a workspace and an approval; cutting
needs the video file, ffmpeg and minutes of processor time. The free server has little memory, and a long video is large.

## Decision

1. **The video never leaves the PC.** GrowthDesk gets the subtitles, and gives back a cut list: a small JSON file with the approved clips.
2. **Whole sentences are the unit.** The AI names sentence numbers, not times, so it can't cut into a word or invent a time.
3. **What is said in the clip is the only proof** for its hook and caption, not the whole video and not the facts about the business.
4. **A bad cut is repaired or dropped, bad words are held.** A person can repair a caption in a moment; a moment that makes no sense isn't worth it.
5. **Pauses are found for the whole video at once.** The nearest pause to an estimated time was often a comma.
6. **The same states and worker as the calendar** (ADR 0016). People post.
7. **Plain Python and ffmpeg,** with nothing to install besides them. The look, the caption style and the loudness come from the YesterOops kit.

## Consequences

- Someone has to run a command. For a client this could become a small desktop job or a worker with more memory; the cut list stays the same.
- Without subtitles there are no clips.
- The files on the PC are not linked to the clips in GrowthDesk; the number and title in the file name connect them.

## Alternatives considered

| Option | Why not |
| --- | --- |
| Cutting on the server | Too little memory on the free plan, and every video would have to be uploaded and stored |
| A clipping service with an API | Costs per minute, the video goes to a third party, and the approval would sit outside GrowthDesk |
| Speech recognition instead of subtitles | Another model to run; our own videos have subtitles. It can be added in front, because it makes an .srt |
| The AI chooses times | It invents them, and each one needs checking |
