// The API the in-page editor gives plugin editor scripts (ICmsExtension.EditorScript). A script
// is an ES module; its default export is called with this object, also set as window.netdocsCms.
// Keep it backward compatible: external plugins build against it. Bump `version` on additions.
import * as yaml from 'js-yaml';

/** A fenced block a plugin editor works on, and how to write it back. */
export interface PluginBlockContext {
  /** Fence info word, such as `template`. */
  lang: string;
  /** Text after the info word on the opening fence line. */
  options: string;
  /** The block's content between the fences. */
  code: string;
  /** The whole block's markdown, fences included. */
  source: string;
  /** Docs-relative path of the page being edited. */
  pagePath: string;
  /** Replaces the content between the fences and redraws the block. */
  apply(code: string): Promise<void>;
  /** Replaces the whole block's markdown. */
  applySource(markdown: string): Promise<void>;
  /** Closes the panel and opens the block in the markdown editor. */
  toSource(): void;
  /**
   * Opens the editor side panel. With `live`, it runs after each change in the panel (debounced)
   * and when the panel closes, so there is no Apply button. An "Edit source" button is added.
   */
  openPanel(title: string, body: HTMLElement, options?: { actions?: HTMLElement[]; live?: () => void | Promise<void> }): void;
}

export interface PluginBlockEditor {
  /** Fence info words this editor opens. */
  fences: string[];
  /** Opens the editor. Return false to open the block in the markdown editor instead. */
  open(ctx: PluginBlockContext): boolean | void;
}

export interface RowListItem<T> { box: HTMLElement; value: () => T }

export interface EditorUi {
  /** Creates an element with attributes (`class` sets className) and children. */
  el<K extends keyof HTMLElementTagNameMap>(tag: K, attrs?: Record<string, string>, ...children: (Node | string)[]): HTMLElementTagNameMap[K];
  button(label: string, title: string, onClick: (e: MouseEvent) => void, cls?: string): HTMLButtonElement;
  /** A labelled form row with an optional hint. */
  field(label: string, control: HTMLElement, hint?: string): HTMLElement;
  input(value: string, placeholder?: string): HTMLInputElement;
  textarea(value: string, rows?: number, code?: boolean): HTMLTextAreaElement;
  select(value: string, options: string[]): HTMLSelectElement;
  checkbox(checked: boolean, label: string): { root: HTMLElement; input: HTMLInputElement };
  /** A list of fieldsets with move and remove buttons. `build` fills a box and returns its value getter. */
  rowList<T>(legend: string, items: T[], build: (item: T, box: HTMLElement) => () => T, blank: () => T, addLabel: string): { root: HTMLElement; value: () => T[] };
}

export interface NetdocsEditorApi {
  version: number;
  registerBlockEditor(editor: PluginBlockEditor): void;
  ui: EditorUi;
  yaml: {
    /** Parses YAML; throws on invalid input. */
    parse(text: string): unknown;
    /** Writes YAML: block style, multi-line strings as `|` blocks, no line wrapping. */
    stringify(value: unknown): string;
  };
  /** Admin app URL, for links to the plugin's settings (`${admin}#/plugins?name=...`). */
  admin: string;
}

export const yamlHelpers: NetdocsEditorApi['yaml'] = {
  parse: (text) => yaml.load(text),
  stringify: (value) => yaml.dump(value, { lineWidth: -1, noRefs: true, quoteStyle: 'double' }),
};
