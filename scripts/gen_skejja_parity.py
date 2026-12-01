"""Generate Skejja parity fixtures from the official skejja_infer.py.

Usage:
    python scripts/gen_skejja_parity.py <bundle_dir> <out.json>

The bundle must contain skejja_infer.py, *.onnx(+.data), tokenizer.json and
calibration.json (the official tar.gz). Output is consumed by
SkejjaParityTests; keep it small and deterministic.
"""
import json
import os
import sys

bundle_dir = os.path.abspath(sys.argv[1])
out_path = sys.argv[2]

sys.path.insert(0, bundle_dir)
from skejja_infer import Skejja  # noqa: E402

model = Skejja(bundle_dir, threads=4)

cases = []

choices = [
    ("I want a refund for the broken laptop I bought last week.",
     ["billing and refunds", "technical support", "sales and upgrades"]),
    ("Vorrei un rimborso per il portatile rotto.",
     ["billing and refunds", "technical support", "sales and upgrades"]),
    ("Quiero un reembolso por el portátil roto.",
     ["billing and refunds", "technical support", "sales and upgrades"]),
    ("Ich möchte eine Rückerstattung für den kaputten Laptop.",
     ["billing and refunds", "technical support", "sales and upgrades"]),
    ("Je veux un remboursement pour l'ordinateur cassé.",
     ["billing and refunds", "technical support", "sales and upgrades"]),
]
for text, options in choices:
    probs = model.choice(text, options).tolist()
    cases.append({"kind": "choice", "text": text, "options": options,
                  "probabilities": probs, "label": int(max(range(len(probs)), key=probs.__getitem__))})

nouls = [
    ("Please send me the invoice before 5pm.", "Does the user want to receive an invoice?"),
    ("What is the weather like tomorrow?", "Does the user want to know the weather?"),
]
for text, question in nouls:
    cases.append({"kind": "noul", "text": text, "question": question,
                  "probability": float(model.noul(text, question))})

scores = [
    ("The server is down and we need it fixed now.",
     ["not urgent", "normal", "urgent"], [0, 1, 2]),
]
for text, levels, values in scores:
    value, probs = model.score(text, levels, values=values)
    cases.append({"kind": "score", "text": text, "levels": levels, "values": values,
                  "value": float(value), "probabilities": [float(p) for p in probs]})

os.makedirs(os.path.dirname(os.path.abspath(out_path)), exist_ok=True)
with open(out_path, "w", encoding="utf-8") as f:
    json.dump(cases, f, ensure_ascii=False, indent=2)
print(f"wrote {len(cases)} cases to {out_path}")
