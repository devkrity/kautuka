# Stable compaction and approval fixture

The archive contains the Gateway registry and the helper's runtime database saved by Stable v0.1.27 at `aa1784ced661ce1895eb870e4e64d371a864c800`.

In the isolated checkout, a test host created one synthetic helper with an in-process scripted model and a tool that required approval. It sent an invoice prompt, ran Stable's manual compaction, completed five synthetic exchanges, and let Stable pause on the model's next tool call. The capture used SQLite backup after the runtime had recorded the pending approval and continuation.

The capture omits auth sessions, clears password hashes, and removes machine-local skill and SQLite extension paths. The MAF history, saved summary, runtime journal, approval, and wait state came from the Stable runtime.
