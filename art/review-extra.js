// Copy verdicts (Dynamic Review Standard v1, section 3): plain text, one line per take, "N. id: verdict (note)", for the chat.
document.getElementById("copyv").addEventListener("click", async () => {
  const lines = [];
  REALMS.forEach(([k, , , , , seeds], ri) => (seeds || SEEDS).forEach((sd, i) => {
    const key = `${k}-s${sd}`, v = state[key] || {};
    lines.push(`${ri + 1}${LET[i]}. ${key}: ${v.verdict || "open"}${v.note ? " (" + v.note + ")" : ""}`);
  }));
  const text = lines.join("\n"), c = document.getElementById("copied");
  try { await navigator.clipboard.writeText(text); c.textContent = " Copied."; }
  catch (_) {
    c.textContent = " Copy was refused: select the text below.";
    const pre = document.createElement("pre"); pre.className = "copied"; pre.textContent = text; c.after(pre);
  }
});
