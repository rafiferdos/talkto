# Engine benchmark (2026-12-12 19:22)
CPU: Ryzen 7 7700, engine: D:\dev\personal\desktop\talkto\engine\build-engine\bin\Release

| model | request | clip (s) | wall (s) | RTF | WER | peak WS tree (MB) | peak private tree (MB) |
|---|---|---|---|---|---|---|---|
| kitten-asr-small-enhanced | cold 60s (incl. load) | 58.9 | 9.82 | 0.167 | 0.6% | 1708 | 1829 |
| kitten-asr-small-enhanced | warm 60s #1 | 58.9 | 8.29 | 0.141 | 0.6% | 1709 | 1829 |
| kitten-asr-small-enhanced | warm 60s #2 | 58.9 | 7.62 | 0.129 | 0.6% | 1713 | 1832 |
| kitten-asr-small-enhanced | warm 10s #1 | 9.9 | 1.30 | 0.132 | 11.5% | 1691 | 1809 |
| kitten-asr-small-enhanced | warm 10s #2 | 9.9 | 1.29 | 0.131 | 11.5% | 1691 | 1809 |
| kitten-asr-small-enhanced | warm 10s #3 | 9.9 | 1.31 | 0.133 | 11.5% | 1691 | 1810 |

_kitten-asr-small-enhanced last transcript (60 s clip):_ Good morning everyone, and thank you for joining today's planning session. I would like to start with a short summary of where the project stands. Over the last two weeks, the team finished the audio capture module, fixed three bugs in the storage layer, and began testing the new export feature with real notes. The most important result is that transcription now runs entirely on this computer, so no recordings ever leave the machine. Next week we will focus on three things. First, making the floating bar feel smooth and responsive. Second, improving the word list so that names and technical terms are corrected automatically. Third, measuring how much memory the speech model uses while it is loaded, and how quickly it is released again after a period of silence. If anyone has questions about this schedule, please send them by email before Thursday afternoon, and I will answer them in the follow-up notes.

| kitten-asr-medium-enhanced | cold 60s (incl. load) | 58.9 | 18.46 | 0.313 | 0.0% | 2988 | 2424 |
| kitten-asr-medium-enhanced | warm 60s #1 | 58.9 | 15.70 | 0.267 | 0.0% | 2988 | 2422 |
| kitten-asr-medium-enhanced | warm 60s #2 | 58.9 | 15.81 | 0.268 | 0.0% | 2989 | 2423 |
| kitten-asr-medium-enhanced | warm 10s #1 | 9.9 | 3.09 | 0.314 | 15.4% | 2968 | 2401 |
| kitten-asr-medium-enhanced | warm 10s #2 | 9.9 | 3.02 | 0.306 | 15.4% | 2969 | 2402 |
| kitten-asr-medium-enhanced | warm 10s #3 | 9.9 | 3.00 | 0.304 | 15.4% | 2969 | 2401 |

_kitten-asr-medium-enhanced last transcript (60 s clip):_ Good morning everyone, and thank you for joining today's planning session. I would like to start with a short summary of where the project stands. Over the last two weeks, the team finished the audio capture module, fixed three bugs in the storage layer, and began testing the new export feature with real notes. The most important result is that transcription now runs entirely on this computer, so no recordings ever leave the machine. Next week we will focus on three things. First, making the floating bar feel smooth and responsive. Second, improving the word list so that names and technical terms are corrected automatically. Third, measuring how much memory the speech model uses while it is loaded, and how quickly it is released again after a period of silence. If anyone has questions about the schedule, please send them by email before Thursday afternoon, and I will answer them in the follow-up notes.


## Summary
- **kitten-asr-small-enhanced**: idle router 16 MB; loaded tree 1686 MB WS / 1805 MB private; OS peak working set of runner 1694 MB; cold 60 s clip 9.82 s; warm 60 s median 8.29 s; warm 10 s median 1.30 s; WER(60 s) 0.6%.
- **kitten-asr-medium-enhanced**: idle router 16 MB; loaded tree 2965 MB WS / 2397 MB private; OS peak working set of runner 2971 MB; cold 60 s clip 18.46 s; warm 60 s median 15.81 s; warm 10 s median 3.02 s; WER(60 s) 0.0%.
