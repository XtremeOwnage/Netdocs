// CMS editor for ```template blocks (template plugin). Loaded by the in-page editor through
// ICmsExtension.EditorScript; uses only the public editor API (window.netdocsCms).
const TYPES = ['string', 'text', 'password', 'int', 'number', 'bool', 'select', 'list', 'group'];
const FIELD_TYPES = ['string', 'text', 'password', 'int', 'number', 'bool', 'select'];
const TYPE_LABELS = {
  string: 'Text (one line)', text: 'Text (multi-line)', password: 'Password or secret', int: 'Whole number', number: 'Number',
  bool: 'Checkbox', select: 'Choice', list: 'List of values', group: 'Repeating group',
};
const WIDGETS = { string: ['', 'textarea'], int: ['', 'range'], number: ['', 'range'], select: ['', 'radio'] };
const WIDGET_LABELS = { '': 'Default', textarea: 'Multi-line box', range: 'Slider', radio: 'Radio buttons' };
const LANGUAGES = ['yaml', 'json', 'bash', 'powershell', 'python', 'toml', 'ini', 'xml', 'hcl', 'dockerfile', 'nginx', 'sql', 'markdown', 'text'];
const INPUT_KEYS = ['name', 'label', 'type', 'widget', 'required', 'default', 'show_if', 'generate', 'min', 'max', 'step', 'minlen', 'maxlen',
  'regex', 'placeholder', 'help', 'options', 'item_type', 'item_label', 'fields', 'min_items', 'max_items', 'add_label'];
const TOP_KEYS = ['title', 'description', 'id', 'class', 'definition_file', 'inputs', 'vars', 'presets', 'zip_name', 'output', 'outputs', 'template', 'template_file'];

export default function register(cms) {
  const { el, button, field, input, textarea, select, checkbox, rowList } = cms.ui;

  const labelled = (s, labels) => {
    for (const o of s.options) if (labels[o.value] !== undefined) o.textContent = labels[o.value];
    return s;
  };
  const numberInput = (v, placeholder = '') => {
    const i = input(v === undefined || v === null ? '' : String(v), placeholder);
    i.type = 'number';
    i.step = 'any';
    return i;
  };
  const text = (v) => (v === undefined || v === null ? '' : String(v));
  const num = (s) => (s.trim() === '' || isNaN(Number(s)) ? undefined : Number(s));
  const str = (s) => (s.trim() === '' ? undefined : s);
  const ordered = (obj, keys) => {
    const out = {};
    for (const k of keys) if (obj[k] !== undefined) out[k] = obj[k];
    for (const k of Object.keys(obj)) if (!keys.includes(k) && obj[k] !== undefined) out[k] = obj[k];
    return out;
  };

  const optionsText = (options) => (options || []).map((o) => {
    if (o && typeof o === 'object') return o.label !== undefined && String(o.label) !== String(o.value) ? `${o.value} = ${o.label}` : text(o.value);
    return text(o);
  }).join('\n');
  const parseOptions = (s) => s.split('\n').map((l) => l.trim()).filter(Boolean).map((l) => {
    const i = l.indexOf(' = ');
    return i < 0 ? l : { value: l.slice(0, i).trim(), label: l.slice(i + 3).trim() };
  });

  const typedDefault = (type, s) => {
    if (s === '') return undefined;
    if (type === 'int' || type === 'number') return num(s) ?? s;
    if (type === 'bool') return s === 'true';
    return s;
  };

  /** One input (or, with nested, one field of a group row). Returns a getter for its YAML map. */
  function inputEditor(item, box, nested) {
    const original = item || {};
    const name = input(text(original.name), 'name (letters, digits, _)');
    name.pattern = '[A-Za-z_][A-Za-z0-9_]*';
    const label = input(text(original.label), 'Shown on the form (defaults to the name)');
    let typeValue = String(original.type || (original.options ? 'select' : 'string')).toLowerCase();
    if (typeValue === 'integer') typeValue = 'int';
    if (typeValue === 'boolean') typeValue = 'bool';
    const type = labelled(select(typeValue, nested ? FIELD_TYPES : TYPES), TYPE_LABELS);
    const widget = labelled(select(text(original.widget), ['', 'textarea', 'range', 'radio']), WIDGET_LABELS);
    const required = checkbox(original.required === true, 'Required');
    const defText = input(Array.isArray(original.default) ? '' : text(original.default), 'Starting value');
    const defBool = checkbox(original.default === true || original.default === 'true', 'Checked by default');
    const min = numberInput(original.min);
    const max = numberInput(original.max);
    const step = numberInput(original.step);
    const minlen = numberInput(original.minlen ?? original.minlength);
    const maxlen = numberInput(original.maxlen ?? original.maxlength);
    const regex = input(text(original.regex ?? original.pattern), 'e.g. [a-z0-9-]+  (the whole value must match)');
    const placeholder = input(text(original.placeholder), 'Grey hint inside the box');
    const help = input(text(original.help), 'Shown under the field');
    const showIf = input(text(original.show_if), nested ? 'e.g. protocol == "TCP" (row fields and inputs)' : 'e.g. expose, or kind == "Deployment"');
    const generate = numberInput(original.generate === true ? 24 : original.generate, 'Empty: no Generate button');
    const options = textarea(optionsText(original.options), 4);
    const itemType = labelled(select(String(original.item_type || 'string'), FIELD_TYPES.filter((t) => t !== 'bool')), TYPE_LABELS);
    const itemLabel = input(text(original.item_label), 'Value');
    const minItems = numberInput(original.min_items);
    const maxItems = numberInput(original.max_items);
    const addLabel = input(text(original.add_label), '+ Add');
    const rows = textarea(Array.isArray(original.default) && original.default.length ? cms.yaml.stringify(original.default) : '', 4);
    const rowsError = el('small', { class: 'ndcms-muted' });
    const fields = nested ? null : rowList('Field', Array.isArray(original.fields) ? original.fields : [],
      (f, b) => inputEditor(f, b, true), () => ({ name: 'field', type: 'string' }), '+ Add field');

    const grid = (...children) => el('div', { class: 'ndcms-grid2' }, ...children);
    const parts = {
      widget: field('Shown as', widget),
      defText: field('Default', defText),
      defBool: el('div', {}, defBool.root),
      range: grid(field('Min', min), field('Max', max)),
      step: field('Step', step, 'Leave empty: 1 for whole numbers, any for numbers.'),
      length: grid(field('Min length', minlen), field('Max length', maxlen)),
      regex: field('Pattern (regex)', regex),
      placeholder: field('Placeholder', placeholder),
      generate: field('Generate button length', generate, 'Adds a button that fills in a random value of this many characters.'),
      options: field('Choices', options, 'One per line. Write "value = Label" to show a different label.'),
      itemType: grid(field('Each value is', itemType), field('Value label', itemLabel)),
      items: grid(field('Min rows', minItems), field('Max rows', maxItems)),
      addLabel: field('Add button label', addLabel),
      rows: el('div', {}, field('Starting rows (YAML list)', rows, 'Optional. A list of values, or of maps with the field names.'), rowsError),
      fields: fields ? field('Fields in each row', fields.root) : el('div'),
    };
    const more = el('details', { class: 'ndcms-tpl-more' }, el('summary', {}, 'Validation, hints and conditions'),
      field('Show only when', showIf, 'A Nunjucks condition. Leave empty to always show the field. A hidden field is empty in the template.'),
      parts.range, parts.step, parts.length, parts.regex, parts.items, parts.placeholder, parts.generate, field('Help', help));
    if (original.show_if) more.open = true;
    box.append(
      grid(field('Name', name, 'Used in the template as {{ name }}.'), field('Label', label)),
      grid(field('Type', type), parts.widget),
      required.root, parts.defText, parts.defBool, parts.options, parts.itemType, parts.addLabel, parts.rows, parts.fields, more,
    );

    const show = (node, on) => { node.style.display = on ? '' : 'none'; };
    const sync = () => {
      const t = type.value;
      const item = t === 'list' ? itemType.value : t;
      const isGroup = t === 'group';
      const isList = t === 'list';
      const numeric = ['int', 'number'].includes(item);
      const textual = ['string', 'text', 'password'].includes(item);
      show(parts.generate, t === 'password');
      show(parts.widget, !!WIDGETS[t]);
      for (const o of widget.options) o.hidden = !(WIDGETS[t] || ['']).includes(o.value);
      if (!(WIDGETS[t] || ['']).includes(widget.value)) widget.value = '';
      show(parts.defText, t !== 'bool' && !isGroup && !isList);
      show(parts.defBool, t === 'bool');
      show(parts.range, numeric);
      show(parts.step, numeric);
      show(parts.length, textual);
      show(parts.regex, textual);
      show(parts.placeholder, textual);
      show(parts.options, item === 'select');
      show(parts.itemType, isList);
      show(parts.items, isGroup || isList);
      show(parts.addLabel, isGroup || isList);
      show(parts.rows, isGroup || isList);
      show(parts.fields, isGroup);
    };
    type.addEventListener('change', sync);
    itemType.addEventListener('change', sync);
    sync();

    return () => {
      const t = type.value;
      const isMulti = t === 'group' || t === 'list';
      const item = t === 'list' ? itemType.value : t;
      const kept = {};
      for (const k of Object.keys(original)) if (!INPUT_KEYS.includes(k)) kept[k] = original[k];
      let rowValues;
      rowsError.textContent = '';
      if (isMulti && rows.value.trim()) {
        try {
          rowValues = cms.yaml.parse(rows.value);
          if (!Array.isArray(rowValues)) { rowsError.textContent = 'Must be a YAML list.'; rowValues = undefined; }
        } catch (e) { rowsError.textContent = String(e.message || e).split('\n')[0]; rowValues = Array.isArray(original.default) ? original.default : undefined; }
      }
      const textual = ['string', 'text', 'password'].includes(item);
      const numeric = ['int', 'number'].includes(item);
      return ordered({
        ...kept,
        name: name.value.trim(),
        label: str(label.value),
        type: t,
        widget: WIDGETS[t] && widget.value ? widget.value : undefined,
        required: required.input.checked ? true : undefined,
        default: isMulti ? rowValues : t === 'bool' ? (defBool.input.checked ? true : undefined) : typedDefault(t, defText.value),
        min: numeric ? num(min.value) : undefined,
        max: numeric ? num(max.value) : undefined,
        step: numeric ? num(step.value) : undefined,
        minlen: textual ? num(minlen.value) : undefined,
        maxlen: textual ? num(maxlen.value) : undefined,
        regex: textual ? str(regex.value) : undefined,
        placeholder: textual ? str(placeholder.value) : undefined,
        help: str(help.value),
        show_if: str(showIf.value.trim()),
        generate: t === 'password' ? num(generate.value) : undefined,
        options: item === 'select' ? parseOptions(options.value) : undefined,
        item_type: t === 'list' && itemType.value !== 'string' ? itemType.value : undefined,
        item_label: t === 'list' ? str(itemLabel.value) : undefined,
        fields: t === 'group' ? fields.value() : undefined,
        min_items: isMulti ? num(minItems.value) : undefined,
        max_items: isMulti ? num(maxItems.value) : undefined,
        add_label: isMulti ? str(addLabel.value) : undefined,
      }, INPUT_KEYS);
    };
  }

  function outputEditor(o, box) {
    const original = o || {};
    const filename = input(text(original.filename ?? original.name), 'e.g. {{ name }}-deployment.yaml');
    const languageList = 'ndcms-tpl-langs';
    const language = input(text(original.language || 'yaml'), 'yaml');
    language.setAttribute('list', languageList);
    if (!document.getElementById(languageList)) document.body.append(el('datalist', { id: languageList }, ...LANGUAGES.map((l) => el('option', { value: l }))));
    const fromFile = checkbox(original.template === undefined && original.template_file !== undefined, 'Read the template from a file');
    const file = input(text(original.template_file), 'templates/deployment.yaml.njk (relative to this page; / for the docs folder)');
    const body = textarea(text(original.template), 16);
    const validate = checkbox(original.validate !== false, 'Check that YAML and JSON output parses');
    const fileField = field('Template file', file);
    const bodyField = field('Template', body, 'Nunjucks: {{ name }}, {% if x %}…{% endif %}, {% for p in ports %}…{% endfor %}, filters quote, yaml, json, b64, indent(n), default(v).');
    const sync = () => { fileField.style.display = fromFile.input.checked ? '' : 'none'; bodyField.style.display = fromFile.input.checked ? 'none' : ''; };
    fromFile.input.addEventListener('change', sync);
    sync();
    box.append(
      el('div', { class: 'ndcms-grid2' }, field('File name', filename, 'Can use template values.'), field('Language', language, 'Highlighting and file extension.')),
      fromFile.root, fileField, bodyField, validate.root,
    );
    return () => {
      const kept = {};
      for (const k of Object.keys(original)) if (!['filename', 'name', 'language', 'template', 'template_file', 'validate'].includes(k)) kept[k] = original[k];
      return {
        ...kept,
        filename: str(filename.value),
        language: str(language.value),
        template: fromFile.input.checked ? undefined : body.value.replace(/[ \t]+$/gm, ''),
        template_file: fromFile.input.checked ? str(file.value) : undefined,
        validate: validate.input.checked ? undefined : false,
      };
    };
  }

  function varEditor(v, box) {
    const name = input(text(v && v.name), 'name');
    name.pattern = '[A-Za-z_][A-Za-z0-9_]*';
    const template = input(text(v && v.template), 'e.g. {{ name }}-{{ namespace }}');
    box.append(el('div', { class: 'ndcms-grid2' }, field('Name', name), field('Value', template)));
    return () => ({ name: name.value.trim(), template: template.value });
  }

  cms.registerBlockEditor({
    fences: ['template'],
    open(ctx) {
      let data;
      try { data = cms.yaml.parse(ctx.code); } catch { return false; }
      if (!data || typeof data !== 'object' || Array.isArray(data)) return false;
      if (data.inputs !== undefined && !Array.isArray(data.inputs)) return false;
      if (data.outputs !== undefined && !Array.isArray(data.outputs)) return false;
      if (data.vars !== undefined && (data.vars === null || typeof data.vars !== 'object' || Array.isArray(data.vars))) return false;

      const comments = (s) => s.split('\n').filter((l) => /^\s*#/.test(l) || /\s#\s/.test(l)).length;
      const losesComments = comments(ctx.code) > comments(cms.yaml.stringify(data));

      const title = input(text(data.title), 'Shown above the form (optional)');
      const description = input(text(data.description), 'One line under the title (optional)');
      const id = input(text(data.id), 'e.g. deploy');
      id.pattern = '[A-Za-z0-9_-]*';
      const cssClass = input(text(data.class), 'e.g. wide');
      const definitionFile = input(text(data.definition_file), 'generators/deployment.yaml (relative to this page; / for the docs folder)');
      const usesFile = data.definition_file !== undefined;
      const inputs = rowList('Input', data.inputs || [], (i, box) => inputEditor(i, box, false),
        () => ({ name: `input${Date.now() % 1000}`, type: 'string' }), '+ Add input');
      const hasSingle = data.template !== undefined || data.template_file !== undefined || data.output !== undefined;
      const single = data.outputs !== undefined ? data.outputs
        : usesFile && !hasSingle ? []
          : [{ ...(data.output && typeof data.output === 'object' ? data.output : {}), template: data.template, template_file: data.template_file }];
      const vars = rowList('Computed value', Object.entries(data.vars || {}).map(([name, template]) => ({ name, template: text(template) })),
        varEditor, () => ({ name: 'full_name', template: '{{ name }}' }), '+ Add computed value');
      const presets = textarea(Array.isArray(data.presets) && data.presets.length ? cms.yaml.stringify(data.presets) : '', 6);
      const presetsError = el('small', { class: 'ndcms-muted' });
      const zipName = input(text(data.zip_name), 'e.g. {{ name }}-manifests.zip');
      const outputs = rowList('Output file', single, outputEditor, () => ({ filename: 'output.yaml', language: 'yaml', template: '' }), '+ Add output file');

      ctx.openPanel('Template generator', el('div', {},
        el('p', { class: 'ndcms-muted' }, 'Readers fill in the inputs and get the rendered file with copy and download buttons. ',
          el('a', { href: `${cms.admin}#/plugins?name=template`, target: '_top' }, 'Plugin settings'), ' · ',
          el('a', { href: 'https://xtremeownage.github.io/Netdocs/plugins/template/', target: '_blank', rel: 'noreferrer' }, 'Template docs ↗')),
        ...(losesComments ? [el('p', { class: 'ndcms-muted' }, '⚠ YAML comments in this block are removed when it is changed here. Use Edit source to keep them.')] : []),
        field('Title', title),
        field('Description', description),
        field('Link ID', id, 'Optional. Prefixes this form\'s values in share links, for pages with more than one form.'),
        field('CSS class', cssClass, 'Optional. Extra classes on the form, for styling with extraCss.'),
        field('Definition file', definitionFile, 'Optional. A YAML file with the same keys as this block, shared by several pages. Keys set here override the file.'),
        field('Inputs', inputs.root, usesFile ? 'Inputs listed here replace the definition file\'s inputs. Leave empty to use the file\'s.' : undefined),
        field('Computed values', vars.root, 'Optional. Values built from the inputs, usable in the templates by name. Later values can use earlier ones.'),
        el('div', {}, field('Presets (YAML)', presets, 'Optional. A list of { name, values } entries. Picking one sets the inputs it lists.'), presetsError),
        field('Output files', outputs.root, usesFile ? 'Leave empty to use the definition file\'s templates.' : 'One file shows on its own. Two or more show as tabs.'),
        field('Zip file name', zipName, 'For Download all, when there are two or more files. Defaults to the title.'),
      ), {
        live: () => {
          const outs = outputs.value();
          const top = {};
          for (const k of Object.keys(data)) if (!TOP_KEYS.includes(k)) top[k] = data[k];
          const inputList = inputs.value();
          const varList = vars.value().filter((v) => v.name);
          let presetList;
          presetsError.textContent = '';
          if (presets.value.trim()) {
            try {
              presetList = cms.yaml.parse(presets.value);
              if (!Array.isArray(presetList)) { presetsError.textContent = 'Must be a YAML list.'; presetList = data.presets; }
            } catch (e) { presetsError.textContent = String(e.message || e).split('\n')[0]; presetList = data.presets; }
          }
          const next = {
            title: str(title.value),
            description: str(description.value),
            id: str(id.value),
            class: str(cssClass.value.trim()),
            definition_file: str(definitionFile.value.trim()),
            inputs: inputList.length || data.inputs !== undefined || !definitionFile.value.trim() ? inputList : undefined,
            vars: varList.length ? Object.fromEntries(varList.map((v) => [v.name, v.template])) : undefined,
            presets: presetList,
            zip_name: str(zipName.value),
            ...top,
          };
          if (outs.length === 0) {
            // Templates come from the definition file.
          } else if (outs.length === 1) {
            const [o] = outs;
            const output = ordered({ filename: o.filename, language: o.language, validate: o.validate }, []);
            for (const k of Object.keys(o)) if (!['filename', 'language', 'validate', 'template', 'template_file'].includes(k)) output[k] = o[k];
            if (Object.keys(output).length) next.output = output;
            if (o.template_file !== undefined) next.template_file = o.template_file;
            else next.template = o.template ?? '';
          } else {
            next.outputs = outs.map((o) => ordered(o, ['filename', 'language', 'validate', 'template_file', 'template']));
          }
          return ctx.apply(cms.yaml.stringify(ordered(next, TOP_KEYS)).replace(/\n$/, ''));
        },
      });
      return true;
    },
  });
}
