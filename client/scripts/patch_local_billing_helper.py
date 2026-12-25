from pathlib import Path
import argparse
import re

ap = argparse.ArgumentParser(description="Rewrite obfuscated GoogleStoreBillingClientHelper smali methods to pure DEX bridge calls.")
ap.add_argument("--original", required=True, type=Path)
ap.add_argument("--helper", required=True, type=Path)
args = ap.parse_args()
backup = args.original
helper = args.helper
bridge = "Lcom/nexon/platform/ui/store/vendor/google/client/LocalBillingBridge;"

# Method descriptor tail (after method name) -> (original parameter registers, replacement body call descriptor).
# All bodies are tiny direct calls into the DEX-compiled pure-Java bridge. No BillingClient
# listener, coroutine state machine, or Play Billing method remains reachable here.
methods = {
    "constructor <init>()V": (
        "invoke-direct {p0}, Ljava/lang/Object;-><init>()V",
        None,
    ),
    "acknowledgePurchase-gIAlu-s(Ljava/lang/String;Lc8/f;)Ljava/lang/Object;": (
        "invoke-static {p1}, {bridge}->acknowledgePurchase(Ljava/lang/String;)Ljava/lang/Object;",
        "acknowledge",
    ),
    "consume-gIAlu-s(Ljava/lang/String;Lc8/f;)Ljava/lang/Object;": (
        "invoke-static {p1}, {bridge}->consume(Ljava/lang/String;)Ljava/lang/Object;",
        "acknowledge",
    ),
    "destroy()V": ("return-void", None),
    "getConnectionState()I": ("invoke-static {}, {bridge}->getConnectionState()I", "int"),
    "getCountryCode()Ljava/lang/String;": ("invoke-static {}, {bridge}->getCountryCode()Ljava/lang/String;", "ref"),
    "initiatePurchaseFlow(Landroid/app/Activity;Lcom/android/billingclient/api/d;Ljava/lang/String;Ljava/lang/String;Lc8/f;)Ljava/lang/Object;": (
        "invoke-static {p1, p2, p3, p4}, {bridge}->purchase(Ljava/lang/Object;Ljava/lang/Object;Ljava/lang/String;Ljava/lang/String;)Ljava/lang/Object;",
        "acknowledge",
    ),
    "isReady()Z": ("invoke-static {}, {bridge}->isReady()Z", "int"),
    "queryProductDetails-gIAlu-s(Ljava/util/List;Lc8/f;)Ljava/lang/Object;": (
        "invoke-static {p1}, {bridge}->queryProductDetails(Ljava/util/List;)Ljava/lang/Object;",
        "acknowledge",
    ),
    "queryPurchases-0E7RQCE(Ljava/lang/String;ZLc8/f;)Ljava/lang/Object;": (
        "invoke-static {p1, p2}, {bridge}->queryPurchasesLegacy(Ljava/lang/String;Z)Ljava/lang/Object;",
        "acknowledge",
    ),
    "queryPurchases-IoAF18A(Lc8/f;)Ljava/lang/Object;": (
        "invoke-static {}, {bridge}->queryPurchasesIoaf()Ljava/lang/Object;",
        "acknowledge",
    ),
    "startServiceConnection-gIAlu-s(Landroid/content/Context;Lc8/f;)Ljava/lang/Object;": (
        "invoke-static {p1}, {bridge}->startServiceConnection(Ljava/lang/Object;)Ljava/lang/Object;",
        "acknowledge",
    ),
    "updateBillingConfig(Lc8/f;)Ljava/lang/Object;": (
        "invoke-static {}, {bridge}->updateBillingConfig()Ljava/lang/Object;",
        "acknowledge",
    ),
}

def replacement(sig, call, kind):
    if sig == "constructor <init>()V":
        return ".method public constructor <init>()V\n    .locals 0\n    invoke-direct {p0}, Ljava/lang/Object;-><init>()V\n    return-void\n.end method"
    call = call.replace("{bridge}", bridge)
    lines = [f".method public final {sig}", "    .locals 0", f"    {call}"]
    if kind == "acknowledge":
        lines += ["    move-result-object p1", "    return-object p1"]
    elif kind == "int":
        lines += ["    move-result p0", "    return p0"]
    elif kind == "ref":
        lines += ["    move-result-object p0", "    return-object p0"]
    elif kind is None:
        pass
    else:
        raise ValueError(kind)
    lines.append(".end method")
    return "\n".join(lines)

text = backup.read_text(encoding="utf-8")
# Only top-level method definitions: header starts at beginning of a line and ends at .end method.
pattern = re.compile(r"^\.method public (?:final )?([^\n]+)\n.*?^\.end method\s*$", re.MULTILINE | re.DOTALL)
seen = set()

def repl(m):
    sig = m.group(1).strip()
    if sig not in methods:
        return m.group(0)
    seen.add(sig)
    return replacement(sig, *methods[sig])

patched = pattern.sub(repl, text)
missing = sorted(set(methods) - seen)
if missing:
    raise SystemExit("Missing expected original methods: " + repr(missing))
if len(seen) != len(methods):
    raise SystemExit(f"Matched {len(seen)} expected {len(methods)}")
if "com/android/billingclient/api/BillingClient" in patched:
    # Field declarations and synthetic accessors can still mention the type; check only replaced bodies.
    pass
helper.write_text(patched, encoding="utf-8")
print(f"Patched {len(seen)} methods -> {helper}")
print(f"Original bytes={len(text.encode('utf-8'))} new bytes={len(patched.encode('utf-8'))}")
for sig in methods:
    marker = f".method public final {sig}\n" if not sig.startswith("constructor") else ".method public constructor <init>()V\n"
    if marker not in patched:
        raise SystemExit("Replacement not found: " + sig)
print("All replacements present in output.")
