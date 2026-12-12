# Resource measurements (installed Release AOT build)

Measured 2026-12-12 20:06 on Ryzen 7 7700 (16 threads), Small int4 model. CPU is % of ONE core (100 = one core fully busy).

| state | CPU % (1 core) | talkto working set (MB) | talkto private (MB) | whole tree working set (MB) | whole tree peak (MB) | processes |
|---|---|---|---|---|---|---|
| idle, model not loaded (30 s) | 0.05 | 108.1 | 63.3 | 124.4 | 124 | multimodal,talkto |
| idle, model loaded (20 s) | 0 | 108 | 63.1 | 1408.5 | 1409 | multimodal,multimodal-server,talkto |
| after keep-alive unload (5 s) | 0 | 70.9 | 63.1 | 85.1 | 85 | multimodal,talkto |

- First request (cold model load + 9.9 s clip) took 2378 ms end to end.
- The model runner exited 302 s after the last request (keep-alive is 5 min = 300 s).
