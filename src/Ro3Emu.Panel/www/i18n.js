// Runs before the page is parsed: shows the panel in the language chosen with the language button. The pages are
// written in English; a dictionary (i18n/<language>.js, I18N.add) maps the English text a page shows to another
// language, and this script rewrites text and a few attributes as they enter the document, so the pages stay as they
// are. Names, numbers and anything else the dictionary does not hold stay as they are. docs/guide/panel.md.
'use strict';

const I18N = (() => {
  const store = 'ro3p-lang';
  const attributes = ['placeholder', 'title', 'aria-label', 'alt', 'data-label'];
  // where the text is code or written by people (a news post): never translated
  const skip = 'script,style,textarea,code,pre,[translate="no"],[contenteditable],.article .text';
  const number = '([-+]?\\d[\\d,.]*)';
  const time = '(\\d+d \\d+h|\\d+h \\d{1,2}m|\\d+m \\d{1,2}s|\\d+[dhms])';
  const timeOnly = new RegExp(`^${time}$`);
  const units = { d: '天', h: '小时', m: '分', s: '秒' };

  const read = key => { try { return localStorage.getItem(key); } catch { return null; } };
  const languages = ['en'];
  const lang = read(store) || preferred();
  const exact = new Map();
  const templates = [];
  const scopes = [];
  const cache = new Map();
  const written = new WeakMap();
  const misses = read('ro3p-i18n-misses') === '1' ? new Set() : null;
  let started = false;

  // The browser's first Chinese or English language, else English.
  function preferred() {
    for (const tag of navigator.languages?.length ? navigator.languages : [navigator.language || '']) {
      if (/^zh\b/i.test(tag)) return 'zh-CN';
      if (/^en\b/i.test(tag)) return 'en';
    }
    return 'en';
  }

  function add(code, entries, scoped = {}) {
    if (!languages.includes(code)) languages.push(code);
    if (code !== lang) return;
    for (const [key, value] of Object.entries(entries)) {
      if (/\{[#t]?\d\}/.test(key)) templates.push(template(key, value));
      else exact.set(key, value);
    }
    templates.sort((a, b) => b.weight - a.weight);
    for (const [selector, map] of Object.entries(scoped)) scopes.push([selector, new Map(Object.entries(map))]);
    cache.clear();
    start();
  }

  // "{0} was moved to {1}." becomes /^(.+?) was moved to (.+?)\.$/; the most literal text is tried first.
  function template(key, value) {
    const slots = [];
    let source = '^', weight = 0, anchor = '';
    for (const part of key.split(/(\{[#t]?\d\})/)) {
      const slot = /^\{([#t]?)(\d)\}$/.exec(part);
      if (slot) {
        slots.push({ kind: slot[1], index: slot[2] });
        source += slot[1] === '#' ? number : slot[1] === 't' ? time : '(.+?)';
      } else if (part) {
        source += part.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
        weight += part.length;
        if (part.length > anchor.length) anchor = part;
      }
    }
    return { re: new RegExp(source + '$', 's'), slots, value, weight, anchor };
  }

  // "3h 05m" (app.js duration, wiki.js timeLeft) in the dictionary's language.
  function duration(text) {
    const parts = text.split(' ');
    if (parts.length === 1 && text.endsWith('m')) return `${text.slice(0, -1)} 分钟`;
    return parts.map(part => `${part.slice(0, -1)} ${units[part.at(-1)]}`).join(' ');
  }

  function lookup(text, depth) {
    const hit = exact.get(text);
    if (hit !== undefined) return hit;
    if (timeOnly.test(text)) return duration(text);
    if (depth > 2) return null;
    for (const t of templates) {
      if (!text.includes(t.anchor)) continue;
      const match = t.re.exec(text);
      if (!match) continue;
      const values = {};
      t.slots.forEach((slot, i) => {
        const value = match[i + 1];
        values[slot.index] = slot.kind === 't' ? duration(value) : slot.kind === '#' ? value : lookup(value, depth + 1) ?? value;
      });
      return t.value.replace(/\{(\d)\}/g, (all, index) => values[index] ?? all);
    }
    return null;
  }

  // The text in the dictionary's language, its leading and trailing spaces kept; the same text when there is none.
  function translate(text, element) {
    if (!/[A-Za-z]/.test(text)) return text;
    const [, lead, core, trail] = /^(\s*)([\s\S]*?)(\s*)$/.exec(text);
    for (const [selector, map] of scopes)
      if (map.has(core) && element.closest(selector)) return lead + map.get(core) + trail;
    let out = cache.get(core);
    if (out === undefined) {
      out = lookup(core, 0) ?? core;
      if (cache.size >= 5000) cache.clear();
      cache.set(core, out);
      if (out === core) misses?.add(core);
    }
    return out === core ? text : lead + out + trail;
  }

  // Each node and attribute remembers what this script wrote into it, so its own writes are left alone.
  function mark(target, key, value) {
    let map = written.get(target);
    if (!map) written.set(target, map = new Map());
    map.set(key, value);
  }
  const wrote = (target, key, value) => written.get(target)?.get(key) === value;

  function text(node) {
    const element = node.parentElement;
    if (!element || wrote(node, '', node.nodeValue) || element.closest(skip)) return;
    if (element.tagName === 'OPTION' && !element.hasAttribute('value')) element.setAttribute('value', element.textContent);
    // the tab title is "<server> · <page>" (app.js route)
    const out = element.tagName === 'TITLE'
      ? node.nodeValue.split(' · ').map(part => translate(part, element)).join(' · ')
      : translate(node.nodeValue, element);
    if (out === node.nodeValue) return;
    mark(node, '', out);
    node.nodeValue = out;
  }

  function attrs(element) {
    for (const name of attributes) {
      const value = element.getAttribute(name);
      if (value === null || wrote(element, name, value)) continue;
      const out = translate(value, element);
      if (out === value) continue;
      mark(element, name, out);
      element.setAttribute(name, out);
    }
  }

  function walk(root) {
    if (root.nodeType === Node.TEXT_NODE) return text(root);
    if (root.nodeType !== Node.ELEMENT_NODE || root.closest(skip)) return;
    attrs(root);
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT, {
      acceptNode: node => node.nodeType === Node.ELEMENT_NODE && node.matches(skip) ? NodeFilter.FILTER_REJECT : NodeFilter.FILTER_ACCEPT,
    });
    for (let node = walker.nextNode(); node; node = walker.nextNode())
      if (node.nodeType === Node.TEXT_NODE) text(node); else attrs(node);
  }

  function start() {
    if (started) return;
    started = true;
    document.documentElement.lang = lang;
    new MutationObserver(records => {
      for (const record of records) {
        if (record.type === 'childList') record.addedNodes.forEach(walk);
        else if (record.type === 'characterData') text(record.target);
        else if (!record.target.closest(skip)) attrs(record.target);
      }
    }).observe(document.documentElement,
      { subtree: true, childList: true, characterData: true, attributes: true, attributeFilter: attributes });
    walk(document.documentElement);
  }

  function set(code) {
    try { localStorage.setItem(store, code); } catch { /* private window: the choice lasts for this page */ }
    location.reload();
  }

  // The language button (index.html) shows the language a click switches to (app.css .lang-btn).
  document.addEventListener('DOMContentLoaded', () => {
    if (started) walk(document.body);
    const next = languages[(Math.max(0, languages.indexOf(lang)) + 1) % languages.length];
    document.getElementById('lang')?.addEventListener('click', () => set(next));
  });

  return { lang, add, set, misses: () => [...(misses ?? [])].sort() };
})();
