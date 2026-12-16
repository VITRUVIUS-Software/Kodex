"""Reference token ids and vectors of multilingual-e5-small, for Kodex.Tests/EmbeddingsTests.cs and e5-reference.json.

Kodex runs the model with ONNX Runtime and its own SentencePiece tokenizer; this is the original (transformers) to check them against.
Run again when the model or its revision changes (Embeddings.Model, the Dockerfile), in a throwaway container, from the repository root:

    docker run --rm -v "$PWD/dev:/work" python:3.12-slim sh -c \
      "pip install -q torch==2.15.0 --index-url https://download.pytorch.org/whl/cpu 1>&2 && pip install -q transformers==5.27.1 sentencepiece==0.2.3 1>&2 && python /work/e5-reference.py" \
      > Kodex.Tests/e5-reference.json

The ids are printed to stderr too, to copy into Kodex.Tests/EmbeddingsTests.cs as constants.
"""
import json
import sys

import torch
from transformers import AutoModel, AutoTokenizer

MODEL = "intfloat/multilingual-e5-small"
REVISION = "614241f622f53c4eeff9890bdc4f31cfecc418b3"
TEXTS = [
    "Образцы бетона хранят в камере нормального твердения 28 суток.",
    "Бетон үлгілерін қалыпты қатаю камерасында сақтау мерзімі өңделеді.",
    "СП РК 5.03-107-2013, п. 4.2",
    # Signs of the norms that SentencePiece normalizes (NFKC): no-break space, №, —, ≥, ±, °C, ², «».
    "№\u00a05 — прочность ≥ 25 МПа при t = 20 ± 2 °C, площадь 1 м², «А»",
]

tokenizer = AutoTokenizer.from_pretrained(MODEL, revision=REVISION)
model = AutoModel.from_pretrained(MODEL, revision=REVISION).eval()


def embed(text):
    batch = tokenizer([text], max_length=512, truncation=True, return_tensors="pt")
    with torch.no_grad():
        hidden = model(**batch).last_hidden_state
    mask = batch["attention_mask"].unsqueeze(-1).float()
    vector = torch.nn.functional.normalize((hidden * mask).sum(1) / mask.sum(1), dim=-1)[0]
    return [round(v, 6) for v in vector.tolist()]


reference = []
for text in TEXTS:
    ids = tokenizer(text)["input_ids"]
    print(text, ids, file=sys.stderr)
    reference.append({"text": text, "ids": ids, "query": embed("query: " + text), "passage": embed("passage: " + text)})
json.dump({"model": MODEL, "revision": REVISION, "texts": reference}, sys.stdout, ensure_ascii=False)
