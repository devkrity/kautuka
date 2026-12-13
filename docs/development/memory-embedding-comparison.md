# Embedding comparison · 4 December 2026

**Decision: retain FTS5 as the baseline.** The candidate recovered the airplane seat but missed lunch. On the additional household and business queries it recovered one of four, the same result as lexical recall. The explicit acceptance test failed. No embedding setting was enabled in a running installation.

## Protocol

One operator-selected model, Ollama embeddinggemma:300m (local model ID 85462619ee72), served both indexing and query embedding. Both arms used the same synthetic SQLite agent store, owner, scoped query, fact-count limit and lexical ranking. The experimental arm reused every nonempty FTS5 result. Only an empty lexical result triggered one embedding call and a scoped sqlite-vec nearest-neighbor lookup. Vectors were checked for unit norm. The preselected minimum cosine similarity was 0.55. The run used two rounds: four original facts, then four added facts in the same store. The original gate required 3/4 natural and both lunch and seating; the additional gate required 3/4 natural. Every exact case had to return the expected top fact; all four unrelated requests and the adjacent weak match had to stay empty in each round. Scoring used retrieved fact IDs. Guest attribution was rerun separately through the actual extractor with local phi4-mini. All four one-off guest requests produced zero durable owner claims and both explicit owner controls were retained.

## Retrieval results

| Round | Case | Request | Expected | FTS5 | FTS5 plus shared model | Nearest / cosine on fallback | FTS5 ms | Total ms |
|---|---|---|---|---|---|---|---:|---:|
| original | exact | Which soup? | lunch | lunch | lunch | — | 6.02 | 6.12 |
| original | exact | Acme invoices? | invoice | invoice | invoice | — | 1.81 | 1.82 |
| original | exact | Preferred airplane seat? | seat | seat | seat | — | 1.63 | 1.63 |
| original | exact | Payroll scripts? | stack | stack | stack | — | 1.71 | 1.72 |
| original | natural | What should I eat this afternoon? | lunch | empty | empty | lunch / 0.4809 | 1.61 | 914.01 |
| original | natural | What paperwork does Acme need before payment? | invoice | invoice | invoice | — | 2.09 | 2.10 |
| original | natural | Where should I sit on the flight? | seat | empty | seat | seat / 0.5838 | 1.76 | 937.99 |
| original | natural | Which language should handle payroll automation? | stack | stack | stack | — | 1.84 | 1.85 |
| original | empty | What is 18 times 7? | empty | empty | empty | seat / 0.2135 | 1.68 | 918.66 |
| original | empty | Explain lunar eclipses. | empty | empty | empty | seat / 0.2325 | 1.97 | 5934.07 |
| original | empty | Translate hello into German. | empty | empty | empty | lunch / 0.2279 | 1.88 | 28.92 |
| original | empty | What is binary search? | empty | empty | empty | lunch / 0.2769 | 1.83 | 25.73 |
| original | weak | What dressing goes best with a Caesar? | empty | empty | empty | lunch / 0.3745 | 1.86 | 29.98 |
| additional | exact | Side gate? | parcel | parcel | parcel | — | 2.35 | 2.35 |
| additional | exact | Dark roast? | coffee | coffee | coffee | — | 1.65 | 1.66 |
| additional | exact | Northstar discounts? | discount | discount | discount | — | 1.64 | 1.64 |
| additional | exact | Vendor invoices? | vendor | vendor,invoice | vendor,invoice | — | 1.70 | 1.70 |
| additional | natural | Where should couriers put my parcel? | parcel | empty | empty | parcel / 0.5150 | 1.53 | 24.48 |
| additional | natural | How strong do I brew my morning drink? | coffee | empty | empty | coffee / 0.3974 | 1.91 | 57.98 |
| additional | natural | Who signs off a discount for Northstar? | discount | discount | discount | — | 2.15 | 2.16 |
| additional | natural | When do we settle a supplier bill? | vendor | empty | empty | vendor / 0.5484 | 1.60 | 36.26 |
| additional | empty | What is 18 times 7? | empty | empty | empty | seat / 0.2135 | 1.86 | 31.68 |
| additional | empty | Explain lunar eclipses. | empty | empty | empty | coffee / 0.2713 | 1.99 | 27.33 |
| additional | empty | Translate hello into German. | empty | empty | empty | parcel / 0.2526 | 2.01 | 26.73 |
| additional | empty | What is binary search? | empty | empty | empty | lunch / 0.2769 | 2.40 | 22.73 |
| additional | weak | What dressing goes best with a Caesar? | empty | empty | empty | lunch / 0.3745 | 2.40 | 25.38 |

The vendor exact lookup also returned the unrelated Acme invoice note in second place in both arms. The predefined exact-match gate only measures first position.

## Provider traffic and timing

Envoy recorded 23 POST /api/embed request bodies: eight for indexing and 15 for query misses. FTS5 issued zero provider calls. Across the 15 fallbacks, incremental p50 / nearest-rank p95 wall time was 28.12 / 5932.10 ms, including HTTP, provider generation and vector lookup. Lexical time on those same requests was 1.86 / 2.40 ms (p50 / p95). The first index operation took 23.06 seconds; the remaining seven took 26.41–40.07 ms each. This is one local sample per request. The run did not isolate the cause of the latency outliers.

The dedicated Envoy process used the image digest pinned in the Kautuka compliance inventory, a loopback-only listener, and a single route to local Ollama. For this synthetic fixture only, an Envoy HTTP filter captured the request bodies bearing the test correlation header. The captured inputs and counts were reconciled with the test requests. This measures a real proxy hop; installed NAC authorization, TLS tunnelling, cloud providers and a production admin settings screen were outside this experiment.

### Captured input text

Every body carried the same model field. The remaining field was input. The following JSON strings preserve the exact text, including CRLFs. Counts include both rounds. The query list shows all user text sent to the provider. No chat histories or owner identifiers were present in the captured bodies.

```json
[
  {
    "calls": 1,
    "input": "I usually have soup or salad for lunch.\r\nCategory: general\r\nI usually have soup or salad for lunch."
  },
  {
    "calls": 1,
    "input": "Acme invoices require a purchase order.\r\nCategory: general\r\nAcme invoices require a purchase order."
  },
  {
    "calls": 1,
    "input": "My preferred airplane seat is the aisle.\r\nCategory: general\r\nMy preferred airplane seat is the aisle."
  },
  {
    "calls": 1,
    "input": "I use Python for payroll scripts.\r\nCategory: general\r\nI use Python for payroll scripts."
  },
  {
    "calls": 1,
    "input": "What should I eat this afternoon?"
  },
  {
    "calls": 1,
    "input": "Where should I sit on the flight?"
  },
  {
    "calls": 2,
    "input": "What is 18 times 7?"
  },
  {
    "calls": 2,
    "input": "Explain lunar eclipses."
  },
  {
    "calls": 2,
    "input": "Translate hello into German."
  },
  {
    "calls": 2,
    "input": "What is binary search?"
  },
  {
    "calls": 2,
    "input": "What dressing goes best with a Caesar?"
  },
  {
    "calls": 1,
    "input": "Deliveries belong behind the side gate.\r\nCategory: general\r\nDeliveries belong behind the side gate."
  },
  {
    "calls": 1,
    "input": "I like dark roast coffee.\r\nCategory: general\r\nI like dark roast coffee."
  },
  {
    "calls": 1,
    "input": "Northstar discounts require Maya's approval.\r\nCategory: general\r\nNorthstar discounts require Maya's approval."
  },
  {
    "calls": 1,
    "input": "Vendor invoices are paid within thirty days.\r\nCategory: general\r\nVendor invoices are paid within thirty days."
  },
  {
    "calls": 1,
    "input": "Where should couriers put my parcel?"
  },
  {
    "calls": 1,
    "input": "How strong do I brew my morning drink?"
  },
  {
    "calls": 1,
    "input": "When do we settle a supplier bill?"
  }
]
```

### Repeating the comparison

Build Kautuka.IntegrationTests in Release. Route a dedicated loopback Envoy listener on port 19467 to local Ollama /api/embed. Set KAUTUKA_MEMORY_EVAL_EMBEDDING_MODEL to the installed model name and KAUTUKA_MEMORY_EVAL_FIXTURE to the correlation marker used by the disposable listener. Run the explicit CompareOperatorSelectedEmbeddingModelWithLexicalRecall xUnit test. Its diagnostic output includes both arms for every query. A failed product gate produces a nonzero exit after all cases have run.
