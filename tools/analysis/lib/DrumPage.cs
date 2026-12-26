using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Analysis;

/// <summary>
/// The drum listening page: each reference beside each scored set's hit. Reads analysisDir/drum-refs (refs.json and the
/// references' audio) and analysisDir/drum-scores/&lt;set&gt;/vs-&lt;piece&gt;.json with its audio; writes
/// analysisDir/drum-refs/listen.html. A score with picture data is drawn on the page; an older one's PNG is shown.
/// </summary>
public static class DrumPage
{
	public static string Write(string analysisDir, IReadOnlyList<(string Key, string Label)> sets)
	{
		var refsDir = Path.Combine(analysisDir, "drum-refs");
		var refs = JsonNode.Parse(File.ReadAllText(Path.Combine(refsDir, "refs.json")))!.AsObject();
		var data = new JsonObject();
		var rows = new StringBuilder();
		foreach (var (piece, meta) in refs)
		{
			rows.Append("<tr><td class=ref><h3>").Append(H(piece)).Append("</h3><div class=m>")
				.Append($"{meta!["rate"]!.GetValue<double>():F0} Hz · {meta["ms"]} ms</div>")
				.Append($"<div>console {Audio(piece + ".console.wav")}</div><div>clean {Audio(piece + ".clean.wav")}</div></td>");
			foreach (var (key, label) in sets)
			{
				var json = Path.Combine(analysisDir, "drum-scores", key, $"vs-{piece}.json");
				if (!File.Exists(json))
				{
					rows.Append("<td></td>");
					continue;
				}
				var d = JsonNode.Parse(File.ReadAllText(json))!.AsObject();
				var rel = $"../drum-scores/{key}/";
				var candidate = d["candidate"]!.GetValue<string>();
				rows.Append($"<td><div class=m>{H(label)}: {H(candidate)}</div>")
					.Append($"<div>full {Audio(rel + candidate)}</div>")
					.Append($"<div>cut, console {Audio(rel + $"vs-{piece}.console.wav")}</div>")
					.Append($"<div>cut, clean {Audio(rel + $"vs-{piece}.clean.wav")}</div>")
					.Append(Scores(d));
				if (d["picture"] is JsonObject picture)
				{
					var id = $"{key}/{piece}";
					data[id] = picture.DeepClone();
					rows.Append($"<canvas data-key='{H(id)}' data-name='{H(candidate)}' width=1040 height=880 title='click to enlarge'></canvas>");
				}
				else if (File.Exists(Path.ChangeExtension(json, ".png")))
					rows.Append($"<a href='{rel}vs-{piece}.png' target=_blank><img src='{rel}vs-{piece}.png'></a>");
				rows.Append("</td>");
			}
			rows.Append("</tr>");
		}
		var head = string.Concat(sets.Select(s => $"<th>{H(s.Label)}</th>"));
		var page = PageHtml.Replace("{head}", head).Replace("{rows}", rows.ToString())
			.Replace("{data}", data.ToJsonString().Replace("</", "<\\/"));
		var path = Path.Combine(refsDir, "listen.html");
		File.WriteAllText(path, page, new UTF8Encoding(false));
		return path;
	}

	private static string H(string s) => WebUtility.HtmlEncode(s);

	private static string Audio(string src) => $"<audio controls preload=none src='{H(src)}'></audio>";

	private static string Scores(JsonObject d)
	{
		static string Part(JsonNode s)
		{
			var o = $"spectral {s["spectral"]!.GetValue<double>():F1} · bands {s["bands"]!.GetValue<double>():F1} · attack {s["attack"]!.GetValue<double>():F1}";
			if (s["pitch"] is JsonValue p)
				o += $" · pitch {p.GetValue<double>():F1} st";
			if (s["wave"] is JsonValue w)
				o += $" · wave {w.GetValue<double>():F2} · first 2/5/10/20 ms "
					+ string.Join("/", s["early_db"]!.AsObject().Select(e => e.Value!.GetValue<double>().ToString("+0;-0;0"))) + " dB";
			return o;
		}
		return $"<div class=s><b>clean</b> {Part(d["clean"]!)}</div><div class=s><b>console</b> {Part(d["console"]!)}</div>"
			+ $"<div class=s>level off {d["level_off_db"]!.GetValue<double>():+0.0;-0.0} dB</div>";
	}

	private const string PageHtml = """
		<!doctype html><meta charset=utf-8><meta name=viewport content="width=device-width,initial-scale=1">
		<title>Drum references</title>
		<style>
		:root{--bg:#fff;--fg:#111;--muted:#666;--line:#ddd;--panel:#fafafa}
		@media (prefers-color-scheme:dark){:root{--bg:#16161a;--fg:#eee;--muted:#999;--line:#333;--panel:#1e1e24}}
		body{font:14px system-ui;margin:16px;background:var(--bg);color:var(--fg)}
		table{border-collapse:collapse} td,th{padding:8px;border-bottom:1px solid var(--line);vertical-align:top;text-align:left}
		h3{margin:0 0 4px} .m,.s{color:var(--muted);font-size:12px;margin:2px 0} .s b{color:var(--fg)}
		audio{height:28px;width:220px;vertical-align:middle} img,canvas{width:380px;margin-top:6px;display:block;cursor:zoom-in}
		canvas.big{width:1040px;cursor:zoom-out}
		</style>
		<h1>Drum references and ours</h1>
		<p>Reference <b>console</b>: the bytes held, as the DAC plays them; <b>clean</b>: the drum without the console's images.
		Ours <b>full</b>: the patch as rendered; <b>cut</b>: aligned, level-matched and cut where the reference ends, then
		degraded as the console would (<b>console</b>) or not (<b>clean</b>). Scores are mean dB apart (pitch: semitones);
		lower is closer. Playing a reference against itself through the degrade scores under 0.5. <b>wave</b>: the body's
		waveform below 1 kHz over its first 50 ms, the error's energy over the reference's (0 the same, about 2 unrelated);
		<b>first ms</b>: our level against the reference's in each stretch after the onset (+ louder). Click a picture to enlarge it.</p>
		<table><tr><th>reference</th>{head}</tr>{rows}</table>
		<script>
		const DATA = {data};
		const MAGMA = [[0,0,4],[28,16,68],[79,18,123],[129,37,129],[181,54,122],[229,80,100],[251,135,97],[254,194,135],[252,253,191]];
		const COOLWARM = [[59,76,192],[141,176,254],[221,221,221],[244,154,123],[180,4,38]];
		function ramp(stops, t) {
		  t = Math.max(0, Math.min(1, t)) * (stops.length - 1);
		  const i = Math.min(stops.length - 2, Math.floor(t)), f = t - i, a = stops[i], b = stops[i + 1];
		  return `rgb(${a.map((v, k) => Math.round(v + (b[k] - v) * f)).join(',')})`;
		}
		function draw(canvas) {
		  const d = DATA[canvas.dataset.key], g = canvas.getContext('2d');
		  const css = getComputedStyle(document.body), fg = css.color, muted = css.getPropertyValue('--muted');
		  g.fillStyle = css.backgroundColor; g.fillRect(0, 0, canvas.width, canvas.height);
		  const W = 500, H = 190, X = [20, 540], Y = [10, 225, 440, 655];
		  g.font = '13px system-ui';
		  function title(x, y, t) { g.fillStyle = fg; g.fillText(t, x, y + 13); }
		  function heat(x, y, m, lo, hi, stops, mask) {
		    const fr = m[0].length, bw = W / fr, bh = (H - 20) / m.length;
		    for (let b = 0; b < m.length; b++) for (let f = 0; f < fr; f++) {
		      const v = m[b][f]; if (v === null || (mask && !mask(b, f))) continue;
		      g.fillStyle = ramp(stops, (v - lo) / (hi - lo));
		      g.fillRect(x + f * bw, y + 20 + (m.length - 1 - b) * bh, Math.ceil(bw), Math.ceil(bh));
		    }
		    g.fillStyle = muted; g.fillText(`${fr * 2} ms`, x + W - 44, y + H + 14);
		  }
		  for (const [col, key] of [[0, 'clean'], [1, 'console']]) {
		    const r = d[key].ref, c = d[key].cand, top = Math.max(...r.flat().filter(v => v !== null)), x = X[col];
		    title(x, Y[0], `${key}: reference, 16 bands (dB)`); heat(x, Y[0], r, top - 60, top, MAGMA);
		    title(x, Y[1], `${key}: ${canvas.dataset.name}`); heat(x, Y[1], c, top - 60, top, MAGMA);
		    const err = c.map((row, b) => row.map((v, f) => v - r[b][f]));
		    title(x, Y[2], `${key}: ours minus reference (±15 dB; red louder)`);
		    heat(x, Y[2], err, -15, 15, COOLWARM, (b, f) => r[b][f] > top - 50);
		  }
		  function lines(x, y, series, label, unit) {
		    const all = series.flatMap(s => s.v).filter(v => v !== null && isFinite(v));
		    if (!all.length) return;
		    const lo = Math.min(...all), hi = Math.max(...all), n = Math.max(...series.map(s => s.v.length));
		    title(x, y, label);
		    g.fillStyle = muted; g.fillText(`${hi.toFixed(unit === 'Hz' ? 0 : 2)} ${unit}`, x + W - 90, y + 13);
		    g.fillText(`${lo.toFixed(unit === 'Hz' ? 0 : 2)}`, x + W - 90, y + H + 14);
		    for (const s of series) {
		      g.strokeStyle = s.color; g.lineWidth = 1.2; g.beginPath(); let pen = false;
		      s.v.forEach((v, i) => {
		        if (v === null) { pen = false; return; }
		        const px = x + i / (n - 1) * W, py = y + 20 + (1 - (v - lo) / (hi - lo || 1)) * (H - 20);
		        pen ? g.lineTo(px, py) : g.moveTo(px, py); pen = true;
		      });
		      g.stroke();
		    }
		  }
		  const blue = '#1f77b4', orange = '#ff7f0e';
		  if (d.pitch) lines(X[0], Y[3], [{v: d.pitch.ref, color: blue}, {v: d.pitch.cand, color: orange}], 'low partial over ms (blue reference)', 'Hz');
		  lines(X[1], Y[3], [{v: d.wave.ref, color: blue}, {v: d.wave.cand, color: orange}], 'first 50 ms, clean (blue reference)', '');
		}
		document.querySelectorAll('canvas[data-key]').forEach(c => {
		  draw(c);
		  c.addEventListener('click', () => c.classList.toggle('big'));
		});
		matchMedia('(prefers-color-scheme: dark)').addEventListener('change', () => document.querySelectorAll('canvas[data-key]').forEach(draw));
		</script>
		""";
}
