// Template plugin runtime: renders each form.nd-template with Nunjucks as its inputs change.
// Nunjucks and js-yaml load from jsDelivr when a page has a template form.
(function () {
  var libs = null;
  var yaml = null;
  // The form being rendered, so uuid() and random() can return its cached values.
  var rand = null;

  var ALPHABET = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

  function randomString(n) {
    var out = "";
    while (out.length < n) {
      var bytes = crypto.getRandomValues(new Uint8Array(n * 2));
      for (var i = 0; i < bytes.length && out.length < n; i++) {
        // 248 = 4 * 62: drop the rest so every character is equally likely.
        if (bytes[i] < 248) out += ALPHABET[bytes[i] % 62];
      }
    }
    return out;
  }

  function uuid4() {
    if (crypto.randomUUID) return crypto.randomUUID();
    var b = crypto.getRandomValues(new Uint8Array(16));
    b[6] = (b[6] & 0x0f) | 0x40;
    b[8] = (b[8] & 0x3f) | 0x80;
    var h = Array.prototype.map.call(b, function (x) { return (x + 0x100).toString(16).slice(1); }).join("");
    return h.slice(0, 8) + "-" + h.slice(8, 12) + "-" + h.slice(12, 16) + "-" + h.slice(16, 20) + "-" + h.slice(20);
  }

  function randomLength(n) {
    n = parseInt(n, 10);
    return isNaN(n) ? 16 : Math.min(Math.max(n, 1), 256);
  }

  // Literal import() URLs, so optimize.offline can self-host them.
  function loadLibs() {
    if (!libs) {
      libs = Promise.all([import("%NUNJUCKS_URL%"), import("%JSYAML_URL%")]).then(function (mods) {
        yaml = mods[1].default || mods[1];
        // The browser bundle is UMD: imported as a module it sets self.nunjucks.
        return makeEnv(window.nunjucks);
      });
      libs.catch(function () { libs = null; });
    }
    return libs;
  }

  function makeEnv(nunjucks) {
    var env = new nunjucks.Environment(null, { autoescape: false, trimBlocks: true, lstripBlocks: true });
    env.addFilter("quote", function (v) { return JSON.stringify(v === undefined || v === null ? "" : String(v)); });
    env.addFilter("json", function (v, indent) { return JSON.stringify(v === undefined ? null : v, null, indent || 0); });
    env.addFilter("yaml", function (v) {
      return yaml.dump(v === undefined ? null : v, { lineWidth: -1, noRefs: true }).replace(/\n$/, "");
    });
    env.addFilter("b64", function (v) {
      var bytes = new TextEncoder().encode(v === undefined || v === null ? "" : String(v));
      var bin = "";
      for (var i = 0; i < bytes.length; i++) bin += String.fromCharCode(bytes[i]);
      return btoa(bin);
    });
    env.addGlobal("uuid", function () { return rand ? rand.next("uuid", 0) : uuid4(); });
    env.addGlobal("random", function (n) {
      var len = randomLength(n);
      return rand ? rand.next("random", len) : randomString(len);
    });
    return env;
  }

  function decode(b64) {
    var bin = atob(b64);
    var bytes = new Uint8Array(bin.length);
    for (var i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
    return JSON.parse(new TextDecoder().decode(bytes));
  }

  // --- Zip ----------------------------------------------------------------------------------

  var crcTable = null;
  function crc32(bytes) {
    if (!crcTable) {
      crcTable = new Uint32Array(256);
      for (var n = 0; n < 256; n++) {
        var c = n;
        for (var k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
        crcTable[n] = c >>> 0;
      }
    }
    var crc = 0xffffffff;
    for (var i = 0; i < bytes.length; i++) crc = crcTable[(crc ^ bytes[i]) & 0xff] ^ (crc >>> 8);
    return (crc ^ 0xffffffff) >>> 0;
  }

  // An uncompressed (stored) zip of [{ name, text }].
  function makeZip(files) {
    var enc = new TextEncoder();
    var now = new Date();
    var time = (now.getHours() << 11) | (now.getMinutes() << 5) | (now.getSeconds() >> 1);
    var date = ((now.getFullYear() - 1980) << 9) | ((now.getMonth() + 1) << 5) | now.getDate();
    var parts = [];
    var central = [];
    var offset = 0;
    files.forEach(function (f) {
      var name = enc.encode(f.name);
      var data = enc.encode(f.text);
      var crc = crc32(data);
      var local = new DataView(new ArrayBuffer(30));
      local.setUint32(0, 0x04034b50, true);
      local.setUint16(4, 20, true);
      local.setUint16(6, 0x0800, true); // UTF-8 names
      local.setUint16(8, 0, true);
      local.setUint16(10, time, true);
      local.setUint16(12, date, true);
      local.setUint32(14, crc, true);
      local.setUint32(18, data.length, true);
      local.setUint32(22, data.length, true);
      local.setUint16(26, name.length, true);
      local.setUint16(28, 0, true);
      parts.push(local.buffer, name, data);
      var dir = new DataView(new ArrayBuffer(46));
      dir.setUint32(0, 0x02014b50, true);
      dir.setUint16(4, 20, true);
      dir.setUint16(6, 20, true);
      dir.setUint16(8, 0x0800, true);
      dir.setUint16(10, 0, true);
      dir.setUint16(12, time, true);
      dir.setUint16(14, date, true);
      dir.setUint32(16, crc, true);
      dir.setUint32(20, data.length, true);
      dir.setUint32(24, data.length, true);
      dir.setUint16(28, name.length, true);
      dir.setUint32(42, offset, true);
      central.push(dir.buffer, name);
      offset += 30 + name.length + data.length;
    });
    var size = central.reduce(function (n, b) { return n + b.byteLength; }, 0);
    var end = new DataView(new ArrayBuffer(22));
    end.setUint32(0, 0x06054b50, true);
    end.setUint16(8, files.length, true);
    end.setUint16(10, files.length, true);
    end.setUint32(12, size, true);
    end.setUint32(16, offset, true);
    return new Blob(parts.concat(central, [end.buffer]), { type: "application/zip" });
  }

  function save(blob, name) {
    var a = document.createElement("a");
    a.href = URL.createObjectURL(blob);
    a.download = name.replace(/[\\/]/g, "_");
    document.body.appendChild(a);
    a.click();
    setTimeout(function () { URL.revokeObjectURL(a.href); a.remove(); }, 0);
  }

  function slug(s) {
    return String(s || "").toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "");
  }

  // --- Values -------------------------------------------------------------------------------

  function controlValue(el, type) {
    if (el.type === "checkbox") return el.checked;
    var v = el.value;
    if (type === "int" || type === "number") {
      if (v.trim() === "") return null;
      var n = type === "int" ? parseInt(v, 10) : parseFloat(v);
      return isNaN(n) ? null : n;
    }
    return v;
  }

  function setControl(el, value) {
    if (el.type === "checkbox") el.checked = value === true || value === "true" || value === 1 || value === "1";
    else if (el.type === "radio") el.checked = el.value === String(value);
    else el.value = value === null || value === undefined ? "" : String(value);
  }

  function scalarControls(root, attr, name) {
    return Array.prototype.filter.call(root.querySelectorAll("[" + attr + "]"), function (el) {
      return el.getAttribute(attr) === name;
    });
  }

  function readScalar(controls, type) {
    if (!controls.length) return null;
    if (controls[0].type === "radio") {
      var picked = controls.filter(function (c) { return c.checked; })[0];
      return picked ? picked.value : "";
    }
    return controlValue(controls[0], type);
  }

  // --- Validation ---------------------------------------------------------------------------

  function checkControl(el) {
    var pattern = el.getAttribute("data-pattern");
    var message = "";
    if (pattern && el.value !== "") {
      var re;
      try { re = new RegExp("^(?:" + pattern + ")$", "u"); } catch (e) {
        try { re = new RegExp("^(?:" + pattern + ")$"); } catch (e2) { re = null; }
      }
      if (re && !re.test(el.value)) message = "Must match " + pattern;
    }
    el.setCustomValidity(message);
    return el.checkValidity();
  }

  function showError(field, el) {
    var slot = field && field.querySelector(":scope > .nd-template__error");
    if (!slot) return;
    slot.textContent = el && !el.validity.valid ? el.validationMessage : "";
    if (field) field.classList.toggle("nd-template__field--invalid", !!(el && !el.validity.valid));
  }

  // --- Forms --------------------------------------------------------------------------------

  function bind(form) {
    if (form.__ndTplBound) return;
    form.__ndTplBound = true;
    var config;
    try { config = decode(form.getAttribute("data-nd-template")); } catch (e) { return; }
    var code = form.querySelector(".nd-template__code");
    var pre = form.querySelector(".nd-template__pre");
    var status = form.querySelector(".nd-template__status");
    var filenameEl = form.querySelector(".nd-template__filename");
    var tabs = Array.prototype.slice.call(form.querySelectorAll("[data-tpl-tab]"));
    var touched = new WeakSet();
    var active = 0;
    var env = null;
    var rendered = [];
    var rowSeq = 0;
    var prefix = config.id ? config.id + "." : "";
    var presetSel = form.querySelector("[data-tpl-preset]");
    var reroll = form.querySelector("[data-tpl-reroll]");

    // uuid() and random() return the same value for the same call on every render, until
    // "New random values" clears them.
    var randCache = [];
    var randUsed = false;
    var randState = {
      i: 0,
      next: function (kind, n) {
        var key = kind + ":" + n;
        var c = randCache[this.i];
        if (!c || c.key !== key) c = randCache[this.i] = { key: key, value: kind === "uuid" ? uuid4() : randomString(n) };
        this.i++;
        randUsed = true;
        return c.value;
      },
    };

    function renderStr(template, data) {
      rand = randState;
      try { return env.renderString(template, data); } finally { rand = null; }
    }

    function inputByName(name) { return config.inputs.filter(function (x) { return x.name === name; })[0]; }

    function group(name) { return form.querySelector('[data-tpl-group="' + name + '"]'); }

    function addRow(input, values) {
      var g = group(input.name);
      if (!g) return null;
      var tpl = g.querySelector("template");
      var holder = document.createElement("div");
      holder.innerHTML = tpl.innerHTML.split("__row__").join(String(++rowSeq));
      var row = holder.firstElementChild;
      if (values !== undefined && values !== null) {
        var obj = input.type === "list" ? { value: values } : values;
        input.fields.forEach(function (f) {
          if (obj[f.name] === undefined) return;
          scalarControls(row, "data-tpl-field", f.name).forEach(function (c) { setControl(c, obj[f.name]); });
        });
      }
      g.querySelector(".nd-template__rows").appendChild(row);
      syncGroup(input);
      return row;
    }

    function syncGroup(input) {
      var g = group(input.name);
      if (!g) return;
      var count = g.querySelectorAll(".nd-template__row").length;
      var add = g.querySelector("[data-tpl-add]");
      if (add) add.disabled = input.maxItems != null && count >= input.maxItems;
      Array.prototype.forEach.call(g.querySelectorAll("[data-tpl-remove]"), function (b) {
        b.disabled = input.minItems != null && count <= input.minItems;
      });
    }

    function readRows(input) {
      var g = group(input.name);
      if (!g) return [];
      return Array.prototype.map.call(g.querySelectorAll(".nd-template__row"), function (row) {
        var obj = {};
        input.fields.forEach(function (f) { obj[f.name] = readScalar(scalarControls(row, "data-tpl-field", f.name), f.type); });
        return input.type === "list" ? obj.value : obj;
      });
    }

    function values() {
      var v = {};
      config.inputs.forEach(function (input) {
        if (input.type === "group" || input.type === "list") v[input.name] = readRows(input);
        else v[input.name] = readScalar(scalarControls(form, "data-tpl-var", input.name), input.type);
      });
      return v;
    }

    // --- show_if and vars ---

    function truthy(expr, data) {
      try { return renderStr("{% if " + expr + " %}1{% endif %}", data) === "1"; } catch (e) { return true; }
    }

    function addVars(data) {
      (config.vars || []).forEach(function (v) {
        try { data[v.name] = renderStr(v.template, data).trim(); } catch (e) { data[v.name] = ""; }
      });
    }

    function wrapper(input) {
      if (input.type === "group" || input.type === "list") return group(input.name);
      var c = scalarControls(form, "data-tpl-var", input.name)[0];
      return c ? c.closest(".nd-template__field") : null;
    }

    // Template data: the form values with hidden fields emptied, plus vars. Shows and hides
    // fields as their show_if conditions change.
    function context() {
      var raw = values();
      var probe = Object.assign({}, raw);
      addVars(probe);
      var data = Object.assign({}, raw);
      config.inputs.forEach(function (input) {
        var el = wrapper(input);
        var visible = !input.showIf || truthy(input.showIf, probe);
        if (el) el.hidden = !visible;
        if (!visible) {
          data[input.name] = input.type === "group" || input.type === "list" ? [] : null;
          return;
        }
        if (input.type !== "group" || !input.fields.some(function (f) { return f.showIf; })) return;
        var g = group(input.name);
        var rows = g ? g.querySelectorAll(".nd-template__row") : [];
        data[input.name] = data[input.name].map(function (obj, i) {
          var rowCtx = Object.assign({}, probe, obj, { row: obj });
          var out = Object.assign({}, obj);
          input.fields.forEach(function (f) {
            if (!f.showIf) return;
            var shown = truthy(f.showIf, rowCtx);
            var c = rows[i] && scalarControls(rows[i], "data-tpl-field", f.name)[0];
            var w = c && c.closest(".nd-template__field");
            if (w) w.hidden = !shown;
            if (!shown) out[f.name] = null;
          });
          return out;
        });
      });
      addVars(data);
      return data;
    }

    function validate(showAll) {
      var ok = true;
      Array.prototype.forEach.call(form.querySelectorAll("input, select, textarea"), function (el) {
        if (el.type === "radio" || el.type === "checkbox" || el.closest("template") || el.hasAttribute("data-tpl-preset")) return;
        if (el.closest("[hidden]")) {
          el.setCustomValidity("");
          showError(el.closest(".nd-template__field"), null);
          return;
        }
        var valid = checkControl(el);
        if (!valid) ok = false;
        if (showAll || touched.has(el) || valid) showError(el.closest(".nd-template__field"), el);
      });
      config.inputs.forEach(function (input) {
        if (input.type !== "group" && input.type !== "list") return;
        var g = group(input.name);
        var count = g ? g.querySelectorAll(".nd-template__row").length : 0;
        if (g && g.hidden) count = Infinity;
        var msg = input.minItems && count < input.minItems ? "Add at least " + input.minItems + "." : "";
        if (msg) ok = false;
        var slot = g && g.querySelector(":scope > .nd-template__error");
        if (slot) slot.textContent = msg;
      });
      return ok;
    }

    var lastData = {};
    function render() {
      if (!env) return;
      randState.i = 0;
      randUsed = false;
      var data = context();
      lastData = data;
      var ok = validate(false);
      rendered = config.outputs.map(function (o, i) {
        var result = { filename: o.filename, text: "", error: null, warning: null };
        try { result.filename = renderStr(o.filename, data).trim() || o.filename; } catch (e) { /* keep the raw name */ }
        try {
          result.text = renderStr(o.template, data);
        } catch (e) {
          result.error = "Template error: " + (e && e.message ? e.message.replace(/^\(unknown path\)\s*/, "") : String(e));
          return result;
        }
        if (o.validate && ok) {
          try {
            if (o.language === "yaml" || o.language === "yml") yaml.loadAll(result.text);
            else if (o.language === "json") JSON.parse(result.text);
          } catch (e) {
            result.warning = "The output is not valid " + o.language.toUpperCase() + ": " + (e.message || String(e)).split("\n")[0];
          }
        }
        if (tabs[i]) tabs[i].textContent = result.filename;
        return result;
      });
      if (reroll) reroll.hidden = !randUsed;
      show(ok);
    }

    function show(ok) {
      var r = rendered[active];
      if (!r) return;
      var o = config.outputs[active];
      filenameEl.textContent = r.filename;
      form.classList.toggle("nd-template--invalid", !ok);
      if (!ok) status.textContent = "Fix the highlighted fields.";
      else status.textContent = r.error || r.warning || "";
      status.className = "nd-template__status" + (!ok || r.error ? " nd-template__status--error" : r.warning ? " nd-template__status--warning" : "");
      if (r.error) return;
      code.className = "nd-template__code language-" + o.language;
      if (window.hljs && o.language !== "text" && window.hljs.getLanguage(o.language)) {
        code.innerHTML = window.hljs.highlight(r.text, { language: o.language, ignoreIllegals: true }).value;
        code.classList.add("hljs");
      } else {
        code.textContent = r.text;
      }
      pre.classList.toggle("nd-template__pre--stale", !ok);
    }

    function flash(button, text) {
      var old = button.getAttribute("data-label") || button.textContent;
      button.setAttribute("data-label", old);
      button.textContent = text;
      setTimeout(function () { button.textContent = old; }, 1500);
    }

    function copyText(text, button) {
      var done = function () { flash(button, "Copied"); };
      if (navigator.clipboard && window.isSecureContext) {
        navigator.clipboard.writeText(text).then(done, function () { fallbackCopy(text); done(); });
      } else {
        fallbackCopy(text);
        done();
      }
    }

    function fallbackCopy(text) {
      var t = document.createElement("textarea");
      t.value = text;
      t.style.position = "fixed";
      t.style.opacity = "0";
      document.body.appendChild(t);
      t.select();
      try { document.execCommand("copy"); } catch (e) { /* nothing else to try */ }
      t.remove();
    }

    // Values that differ from the page's defaults, as query parameters.
    var initial = null;
    function shareLink() {
      var data = values();
      var url = new URL(location.href);
      config.inputs.forEach(function (input) {
        var key = prefix + input.name;
        // Secrets stay out of URLs.
        if (input.type === "password") { url.searchParams.delete(key); return; }
        var value = data[input.name];
        var text = typeof value === "object" && value !== null ? JSON.stringify(value) : value === null ? "" : String(value);
        var start = initial[input.name];
        var startText = typeof start === "object" && start !== null ? JSON.stringify(start) : start === null ? "" : String(start);
        if (text === startText) url.searchParams.delete(key);
        else url.searchParams.set(key, text);
      });
      url.hash = form.id;
      return url.toString();
    }

    function setValue(input, value) {
      if (input.type === "group" || input.type === "list") {
        var g = group(input.name);
        if (!g) return;
        g.querySelector(".nd-template__rows").innerHTML = "";
        (Array.isArray(value) ? value : []).forEach(function (r) { addRow(input, r); });
        for (var i = g.querySelectorAll(".nd-template__row").length; i < (input.minItems || 0); i++) addRow(input, null);
        syncGroup(input);
      } else {
        scalarControls(form, "data-tpl-var", input.name).forEach(function (c) { setControl(c, value); mirror(c); });
      }
    }

    function applyPreset(preset) {
      config.inputs.forEach(function (input) {
        if (Object.prototype.hasOwnProperty.call(preset.values, input.name)) setValue(input, preset.values[input.name]);
      });
      Array.prototype.forEach.call(form.querySelectorAll(".nd-template__field--invalid"), function (f) { f.classList.remove("nd-template__field--invalid"); });
      schedule();
    }

    function prefill() {
      var params = new URLSearchParams(location.search);
      config.inputs.forEach(function (input) {
        var key = prefix + input.name;
        if (!params.has(key)) return;
        var raw = params.get(key);
        if (input.type === "group" || input.type === "list") {
          var rows;
          try { rows = JSON.parse(raw); } catch (e) { return; }
          if (!Array.isArray(rows)) return;
          var g = group(input.name);
          g.querySelector(".nd-template__rows").innerHTML = "";
          rows.forEach(function (r) { addRow(input, r); });
          syncGroup(input);
        } else {
          scalarControls(form, "data-tpl-var", input.name).forEach(function (c) { setControl(c, raw); });
        }
      });
    }

    // Rows from `default`, then values from the URL.
    initial = {};
    config.inputs.forEach(function (input) {
      if (input.type !== "group" && input.type !== "list") return;
      (input.rows || []).forEach(function (r) { addRow(input, r); });
      var count = group(input.name) ? group(input.name).querySelectorAll(".nd-template__row").length : 0;
      for (var i = count; i < (input.minItems || 0); i++) addRow(input, null);
      syncGroup(input);
    });
    initial = values();
    prefill();

    var timer = 0;
    function schedule() { clearTimeout(timer); timer = setTimeout(render, 120); }
    function edited(e) {
      if (!presetSel) return;
      if (e.target === presetSel) {
        var p = config.presets && config.presets[parseInt(presetSel.value, 10)];
        if (p && e.type === "change") applyPreset(p);
      } else {
        presetSel.value = "";
      }
    }
    form.addEventListener("input", function (e) { edited(e); touched.add(e.target); mirror(e.target); schedule(); });
    form.addEventListener("change", function (e) { edited(e); touched.add(e.target); schedule(); });
    form.addEventListener("focusout", function (e) { if (e.target.matches && e.target.matches("input, select, textarea")) { touched.add(e.target); schedule(); } });
    form.addEventListener("click", function (e) {
      var t = e.target.closest ? e.target.closest("button") : null;
      if (!t || !form.contains(t)) return;
      if (t.hasAttribute("data-tpl-add")) {
        var name = t.closest("[data-tpl-group]").getAttribute("data-tpl-group");
        var input = config.inputs.filter(function (x) { return x.name === name; })[0];
        var row = addRow(input, null);
        var first = row && row.querySelector("input, select, textarea");
        if (first) first.focus();
        schedule();
      } else if (t.hasAttribute("data-tpl-remove")) {
        var g = t.closest("[data-tpl-group]");
        var inp = config.inputs.filter(function (x) { return x.name === g.getAttribute("data-tpl-group"); })[0];
        t.closest(".nd-template__row").remove();
        syncGroup(inp);
        schedule();
      } else if (t.hasAttribute("data-tpl-tab")) {
        active = parseInt(t.getAttribute("data-tpl-tab"), 10);
        tabs.forEach(function (b) { b.setAttribute("aria-selected", b === t ? "true" : "false"); });
        show(validate(false));
      } else if (t.hasAttribute("data-tpl-copy")) {
        if (!validate(true)) return;
        if (rendered[active] && !rendered[active].error) copyText(rendered[active].text, t);
      } else if (t.hasAttribute("data-tpl-download")) {
        if (!validate(true)) return;
        var r = rendered[active];
        if (!r || r.error) return;
        save(new Blob([r.text], { type: "text/plain;charset=utf-8" }), r.filename);
      } else if (t.hasAttribute("data-tpl-zip")) {
        if (!validate(true)) return;
        if (rendered.some(function (x) { return x.error; })) {
          status.textContent = "Fix the template errors before downloading.";
          status.className = "nd-template__status nd-template__status--error";
          return;
        }
        var seen = {};
        var files = rendered.map(function (x) {
          var name = x.filename.replace(/\\/g, "/").replace(/^\/+/, "").replace(/(^|\/)\.\.(?=\/|$)/g, "$1_");
          var base = name;
          for (var n = 2; seen[name]; n++) name = base.replace(/(\.[^./]*)?$/, "-" + n + "$1");
          seen[name] = true;
          return { name: name, text: x.text };
        });
        var zipName = "";
        if (config.zipName) { try { zipName = renderStr(config.zipName, lastData).trim(); } catch (e) { zipName = ""; } }
        if (!zipName) zipName = (slug(config.title) || "files") + ".zip";
        if (!/\.zip$/i.test(zipName)) zipName += ".zip";
        save(makeZip(files), zipName);
      } else if (t.hasAttribute("data-tpl-reroll")) {
        randCache = [];
        render();
      } else if (t.hasAttribute("data-tpl-reveal")) {
        var secret = t.parentElement.querySelector("input");
        var showing = secret.type === "text";
        secret.type = showing ? "password" : "text";
        t.textContent = showing ? "Show" : "Hide";
      } else if (t.hasAttribute("data-tpl-generate")) {
        var target = t.parentElement.querySelector("input");
        target.value = randomString(randomLength(t.getAttribute("data-tpl-generate")));
        target.dispatchEvent(new Event("input", { bubbles: true }));
      } else if (t.hasAttribute("data-tpl-link")) {
        copyText(shareLink(), t);
      }
    });

    function mirror(el) {
      var name = el.getAttribute && el.getAttribute("data-tpl-var");
      if (!name || el.type !== "range") return;
      scalarControls(form, "data-tpl-mirror", name).forEach(function (m) { m.textContent = el.value; });
    }
    Array.prototype.forEach.call(form.querySelectorAll('input[type="range"][data-tpl-var]'), mirror);

    loadLibs().then(function (e) { env = e; render(); }, function (err) {
      code.textContent = "";
      status.textContent = "The template engine could not load: " + err.message;
      status.className = "nd-template__status nd-template__status--error";
    });
  }

  function bindAll() { document.querySelectorAll("form.nd-template").forEach(bind); }
  if (window.document$ && typeof window.document$.subscribe === "function") {
    window.document$.subscribe(bindAll);
  } else if (document.readyState !== "loading") {
    bindAll();
  } else {
    document.addEventListener("DOMContentLoaded", bindAll);
  }
})();
