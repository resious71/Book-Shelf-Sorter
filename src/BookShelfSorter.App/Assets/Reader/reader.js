'use strict';
// 독서대의 읽기 화면. 책의 글은 스크립트를 막은 iframe 안에 두고, 쪽 나누기와 넘기기는 여기서 한다.
const COLORS = { yellow: '#ffe066', green: '#a5e3a0', blue: '#a3d2ff', pink: '#ffb8d1' };
const COLOR_NAMES = { yellow: '노랑', green: '초록', blue: '파랑', pink: '분홍' };
/** 펜의 색. 뒤의 것은 어두운 배경에서 쓴다. */
const INKS = { black: ['#222222', '#ece8e0'], red: ['#d92d20', '#ff7b70'], blue: ['#1d5fd1', '#7db0ff'], green: ['#1e8e3e', '#6fd18a'], orange: ['#e8750a', '#ffab57'], purple: ['#8a3fd1', '#c79bff'] };
const INK_WIDTH = 2.4;
const THEME = { Light: null, Sepia: { ink: '#4a3a24', link: '#8a4b14' }, Dark: { ink: '#d3d0ca', link: '#8ab8ff' } };
const $ = id => document.getElementById(id);
const port = $('port'), stage = $('stage'), bar = $('bar'), note = $('note'), busy = $('busy');
const post = message => window.chrome.webview.postMessage(message);
const sleep = ms => new Promise(done => setTimeout(done, ms));

let book = null;      // { base, kind, chapters: [{path, weight}], rtl }
let prefs = {};
let marks = [], headings = [];
let inks = [];        // 펜으로 그은 획(R119). { id, c, s, g, color, p }
let views = [];       // 화면 뒤에 미리 준비해 두는 쪽도 들어 있다.
let shown = [];       // 지금 보이는 쪽. 두 쪽 보기에서는 [왼쪽, 오른쪽]을 읽는 순서로 담는다.
let place = { c: 0, p: 0 };
let zoom = 1, hit = null, said = null, session = 0;
let total = 0, before = [];

const isFlow = () => book.kind === 'Flow';
const isScroll = () => isFlow() && prefs.layout === 'Scroll';
const url = path => book.base + path.split('/').map(encodeURIComponent).join('/');

// ── 글자의 위치 ──
// 위치는 장의 본문에 있는 글자를 앞에서부터 센 값이라, 글자 크기나 화면이 바뀌어도 그대로다.

class Letters {
  constructor(root) {
    this.nodes = [];
    this.starts = [];
    this.length = 0;
    if (!root) return;
    const walker = root.ownerDocument.createTreeWalker(root, 4, x => /^(style|script|title|noscript)$/i.test(x.parentNode.localName) ? 2 : 1);
    while (walker.nextNode()) {
      this.nodes.push(walker.currentNode);
      this.starts.push(this.length);
      this.length += walker.currentNode.data.length;
    }
  }
  indexAt(offset) {
    let low = 0, high = this.nodes.length - 1;
    while (low < high) {
      const middle = (low + high + 1) >> 1;
      if (this.starts[middle] <= offset) low = middle; else high = middle - 1;
    }
    return low;
  }
  at(offset) {
    const i = this.indexAt(offset);
    return [this.nodes[i], Math.min(Math.max(0, offset - this.starts[i]), this.nodes[i].data.length)];
  }
  offsetOf(node, offset) {
    if (node.nodeType === 3) {
      const i = this.nodes.indexOf(node);
      return i < 0 ? -1 : this.starts[i] + offset;
    }
    const range = node.ownerDocument.createRange();
    range.setStart(node, offset);
    for (let low = 0, high = this.nodes.length; ;) { // 그 자리 뒤에 있는 첫 글
      if (low >= high) return low < this.nodes.length ? this.starts[low] : this.length;
      const middle = (low + high) >> 1;
      if (range.comparePoint(this.nodes[middle], 0) < 0) low = middle + 1; else high = middle;
    }
  }
  range(first, last) {
    const range = this.nodes[0].ownerDocument.createRange();
    range.setStart(...this.at(first));
    range.setEnd(...this.at(last));
    return range;
  }
  text(first, last) {
    let text = '';
    for (let i = this.indexAt(first); i < this.nodes.length && this.starts[i] < last; i++) text += this.nodes[i].data.slice(Math.max(0, first - this.starts[i]), last - this.starts[i]);
    return text;
  }
}

// ── 쪽 하나 ──

class View {
  constructor() {
    this.el = document.createElement('div');
    this.el.className = 'page';
    this.el.innerHTML = '<div class="back"></div><div class="front"><div class="wrap"></div><div class="head"></div><div class="foot"></div><div class="gutter"></div><div class="ribbon" hidden></div><div class="shade"></div></div>';
    [this.back, this.front] = this.el.children;
    [this.wrap, this.head, this.foot, , this.ribbon, this.shade] = this.front.children;
    this.ink = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    this.ink.setAttribute('class', 'ink');
    this.ribbon.before(this.ink);
    listenInk(this);
    this.frame = document.createElement('iframe');
    this.frame.setAttribute('sandbox', 'allow-same-origin'); // 책 안의 스크립트는 실행하지 않는다.
    this.frame.title = '책 본문';
    this.wrap.append(this.frame);
    stage.append(this.el);
    this.clear();
  }
  clear() {
    this.c = -1; this.p = 0; this.pages = 1; this.letters = null; this.loading = null; this.stamp = ''; this.inked = []; this.live = null;
  }
  get doc() { return this.frame.contentDocument; }
  get win() { return this.frame.contentWindow; }

  async load(c) {
    if (this.c === c && this.loading) return this.loading;
    this.clear();
    this.c = c;
    return this.loading = this.read(c);
  }
  async read(c) {
    const mine = session;
    await new Promise(done => {
      this.frame.onload = done;
      this.frame.onerror = done;
      this.frame.src = url(book.chapters[c].path);
    });
    if (mine !== session || this.c !== c) return;
    const doc = this.doc;
    this.style = doc.createElement('style');
    (doc.head ?? doc.documentElement).append(this.style);
    if (!isFlow()) await this.measure();
    await Promise.race([doc.fonts.ready, sleep(800)]);
    listen(this);
    pointAs(this);
    this.letters = new Letters(doc.body);
  }
  /** 쪽이 정해진 책의 크기를 알아낸다. */
  async measure() {
    const doc = this.doc;
    const size = /width\s*=\s*([\d.]+).*?height\s*=\s*([\d.]+)/i.exec(doc.querySelector('meta[name=viewport]')?.content ?? '');
    const image = doc.images[0];
    if (size) [this.w, this.h] = [+size[1], +size[2]];
    else {
      if (image) await image.decode().catch(() => {});
      [this.w, this.h] = image?.naturalWidth ? [image.naturalWidth, image.naturalHeight] : [800, 1100];
    }
    this.picture = image?.dataset.src ? image : null;
  }
  /** 글자가 따로 있는 쪽(PDF)에 고를 수 있는 글자를 겹친다. */
  async addText() {
    const body = this.doc.body, path = body.dataset.text, c = this.c;
    if (!path || this.hasText) return;
    this.hasText = true;
    const html = await (await fetch(new URL(path, this.frame.src))).text();
    if (this.c !== c || this.doc.body !== body) return;
    const layer = this.doc.createElement('div');
    layer.innerHTML = html;
    body.append(layer);
    const words = [...layer.querySelectorAll('.w')], widths = words.map(x => x.offsetWidth);
    words.forEach((x, i) => { if (widths[i]) x.style.transform = `scaleX(${x.dataset.w / widths[i]})`; });
    this.letters = new Letters(body);
    this.paint();
  }

  /** 크기와 보기 설정에 맞춰 글을 다시 놓는다. */
  layout(size) {
    const stamp = JSON.stringify([size, prefs, zoom, this.c]);
    if (stamp === this.stamp) return;
    this.stamp = stamp;
    if (isFlow()) this.flow(size); else this.fix(size);
  }
  flow({ w, h, margin, inner }) {
    const top = isScroll() ? 0 : 38, scale = prefs.fontSize / 100, theme = THEME[prefs.theme];
    Object.assign(this.wrap.style, { left: isScroll() ? 0 : margin + 'px', right: isScroll() ? 0 : margin + 'px', top: top + 'px', bottom: top + 'px' });
    this.width = isScroll() ? w : w - margin - inner;
    this.height = h - top * 2;
    Object.assign(this.frame.style, { width: this.width + 'px', height: this.height + 'px', transform: '' });
    const gap = 40;
    let css = isScroll()
      ? `html{overflow-y:auto!important;overflow-x:hidden!important;margin:0!important;padding:0!important}body{margin:0 auto!important;padding:28px ${margin}px 60px!important;max-width:${SCROLL_WIDTH + margin * 2}px!important;width:auto!important;height:auto!important;box-sizing:border-box!important}`
      : `html{overflow:hidden!important;margin:0!important;padding:0!important;width:${this.width}px!important;height:${this.height}px!important;column-width:${this.width}px!important;column-gap:${gap}px!important;column-fill:auto!important}
         body{margin:0!important;padding:0!important;width:auto!important;max-width:none!important;height:auto!important;columns:auto!important;position:static!important;overflow:visible!important}`;
    const tall = (isScroll() ? this.height * .9 : this.height - 2) / scale;
    css += `html,body{writing-mode:horizontal-tb!important}body{zoom:${scale};overflow-wrap:break-word;color:${theme ? theme.ink : '#1f1f1f'}}
      img,svg,video{max-width:100%!important;max-height:${tall}px!important;object-fit:contain;break-inside:avoid}img{height:auto}
      table{max-width:100%}pre{white-space:pre-wrap!important}h1,h2,h3,h4{break-after:avoid}*{orphans:1;widows:1}`;
    if (prefs.font) css += `body,body *:not(code):not(pre):not(kbd):not(samp){font-family:"${prefs.font.replace(/["\\]/g, '')}",sans-serif!important}`;
    if (prefs.lineHeight) css += `body,body p,body div,body li,body blockquote,body dd,body span{line-height:${prefs.lineHeight}!important}`;
    if (theme) css += `html,body{background:transparent!important}body,body *:not(img):not(svg):not(svg *){color:inherit!important;background-color:transparent!important;border-color:currentColor!important}body{color:${theme.ink}!important}body a,body a *{color:${theme.link}!important}`;
    this.style.textContent = css + paintCss();
    const root = this.doc.documentElement;
    if (isScroll()) this.pages = Math.max(1, Math.ceil((root.scrollHeight - 4) / this.height));
    else {
      this.pages = Math.max(1, Math.round((root.scrollWidth + gap) / (this.width + gap)));
      this.stride = this.pages > 1 ? (root.scrollWidth + gap) / this.pages : this.width + gap;
    }
    this.paint();
  }
  fix({ w, h, align }) {
    const fit = prefs.fitWidth ? w / this.w : Math.min(w / this.w, h / this.h);
    this.scale = fit * zoom;
    const [pw, ph] = [this.w * this.scale, this.h * this.scale];
    this.size = [pw, ph];
    Object.assign(this.wrap.style, { left: 0, right: 0, top: 0, bottom: 0 });
    Object.assign(this.frame.style, { width: this.w + 'px', height: this.h + 'px', transform: `scale(${this.scale})` });
    const isPdf = !!this.picture;
    this.style.textContent = `html,body{margin:0!important;padding:0!important;overflow:hidden!important}${isPdf || this.doc.images.length === 1 && !this.letters?.length ? 'body>img{display:block;position:absolute;left:0;top:0}' : ''}
      .w{position:absolute;white-space:pre;color:transparent!important;transform-origin:0 0;line-height:1;font-family:sans-serif}
      ${isPdf && prefs.theme === 'Dark' ? 'body>img{filter:invert(.88) hue-rotate(180deg)}' : ''}${isPdf && prefs.theme === 'Sepia' ? 'body>img{filter:sepia(.45) brightness(.96)}' : ''}` + paintCss();
    if (this.picture) {
      const pixels = Math.ceil(pw * devicePixelRatio / 200) * 200, src = `${this.picture.dataset.src}?w=${pixels}`;
      if (this.picture.getAttribute('src') !== src) {
        this.picture.src = src;
        this.drawn = this.picture.decode().catch(() => {});
      }
    }
    this.pages = 1;
    this.paint();
    this.addText();
  }

  show(p) {
    this.p = Math.min(Math.max(0, p), this.pages - 1);
    if (isFlow()) this.settle();
    if (isFlow() && !isScroll()) {
      this.head.textContent = p < this.pages ? headings[headingAt(this, this.p)]?.title ?? '' : '';
      this.foot.textContent = p < this.pages ? `${this.p + 1} / ${this.pages}` : '';
      this.wrap.style.visibility = p < this.pages ? '' : 'hidden'; // 장이 왼쪽에서 끝났으면 오른쪽은 빈 종이다.
    } else this.head.textContent = this.foot.textContent = '';
    this.blank = p >= this.pages;
  }
  settle() {
    if (!isScroll()) this.doc.documentElement.scrollLeft = Math.round(this.p * this.stride);
  }
  /** 장의 글자 위치가 있는 쪽. */
  pageOf(offset) {
    if (!isFlow() || !this.letters.length) return 0;
    const root = this.doc.documentElement;
    for (let i = this.letters.indexAt(offset), first = true; i < this.letters.nodes.length; i++, first = false) {
      const node = this.letters.nodes[i], range = this.doc.createRange();
      const from = first ? Math.min(offset - this.letters.starts[i], Math.max(0, node.data.length - 1)) : 0;
      range.setStart(node, Math.max(0, from));
      range.setEnd(node, node.data.length);
      const box = range.getClientRects()[0];
      if (box) return isScroll() ? (box.top + root.scrollTop) / this.height : Math.min(this.pages - 1, Math.max(0, Math.floor((box.left + root.scrollLeft + 2) / this.stride)));
    }
    return this.pages - 1;
  }
  /** 글자가 있는 자리. 장의 처음부터 잰다. */
  boxAt(offset) {
    const { nodes, starts } = this.letters, root = this.doc.documentElement, range = this.doc.createRange();
    for (let i = this.letters.indexAt(offset), from = offset - starts[i]; i < nodes.length; i++, from = 0) {
      const length = nodes[i].data.length, at = Math.min(Math.max(0, from), Math.max(0, length - 1));
      range.setStart(nodes[i], at);
      range.setEnd(nodes[i], Math.min(length, at + 1));
      let box = range.getClientRects()[0];
      if (!box) { // 줄 끝의 빈칸은 자리가 없다.
        range.setEnd(nodes[i], length);
        box = range.getClientRects()[0];
      }
      if (box) return { x: box.left + root.scrollLeft, y: box.top + root.scrollTop };
    }
    return null;
  }

  // ── 펜으로 쓴 메모 ──
  // 글 위주의 책에서는 가까운 글자에서 잰 거리로 담아, 글이 움직이면 따라간다. 글이 없는 쪽은 그 글자에서 몇 쪽 떨어졌는지(g)를 함께 담는다.

  get inset() { return [parseFloat(this.wrap.style.left) || 0, parseFloat(this.wrap.style.top) || 0]; }
  /** 획의 (0, 0)이 놓일 자리와 배율. 지금 쪽에 없으면 null. */
  origin({ s, g }) {
    if (!isFlow()) return { x: 0, y: 0, k: this.scale };
    const k = prefs.fontSize / 100, [left, top] = this.inset, { scrollTop } = this.doc.documentElement;
    if (g != null) {
      const page = this.pageOf(s) + g;
      if (isScroll()) return { x: left, y: page * this.height - scrollTop, k };
      return Math.round(page) === this.p ? { x: left, y: top, k } : null;
    }
    const box = this.letters.length ? this.boxAt(s) : null;
    if (!box) return null;
    if (isScroll()) return { x: box.x, y: box.y - scrollTop, k };
    const page = Math.floor((box.x + 2) / this.stride);
    return page === this.p ? { x: left + box.x - Math.round(page * this.stride), y: top + box.y, k } : null;
  }
  /** 새 획을 붙일 글자. 이미 쓴 획의 가까이에 쓰면 같은 글자에 붙여, 글이 움직여도 글씨가 흩어지지 않게 한다. */
  anchor(x, y) {
    if (!isFlow()) return { s: 0, g: null };
    const near = 36 * prefs.fontSize / 100;
    const mate = this.inked.find(({ box }) => x > box[0] - near && x < box[2] + near && y > box[1] - near && y < box[3] + near);
    if (mate) return { s: mate.ink.s, g: mate.ink.g };
    const [left, top] = this.inset, { scrollTop } = this.doc.documentElement;
    if (this.letters.length) {
      const px = Math.min(Math.max(1, x - left), this.width - 2);
      for (const dy of [0, -24, 24, -60, 60, -120, 120, -220, 220, -360, 360, -600, 600]) {
        const py = Math.min(Math.max(1, y - top), this.height - 2) + dy;
        if (py < 0 || py > this.height) continue;
        const spot = this.doc.caretPositionFromPoint(px, py);
        if (spot?.offsetNode.nodeType !== 3) continue;
        const s = this.letters.offsetOf(spot.offsetNode, spot.offset);
        if (s >= 0 && this.origin({ s, g: null })) return { s, g: null };
      }
    }
    const s = this.letters.length ? Math.min(this.first(), this.letters.length - 1) : 0;
    return { s, g: (isScroll() ? scrollTop / this.height : this.p) - this.pageOf(s) };
  }
  /** 글자 크기나 쪽이 바뀌어 쪽 밖으로 나간 글씨를 쪽 안으로 옮긴다. */
  inside(at, [l, t, r, b]) {
    if (!isFlow()) return at;
    const w = isScroll() ? this.width : this.front.clientWidth, h = isScroll() ? Infinity : this.front.clientHeight, edge = INK_WIDTH;
    const k = Math.min(at.k, (w - edge * 2) / Math.max(1, r - l), (h - edge * 2) / Math.max(1, b - t));
    const fit = (x, low, high, most) => Math.max(edge - low * k, Math.min(x, most - edge - high * k));
    return { x: fit(at.x, l, r, w), y: isScroll() ? at.y : fit(at.y, t, b, h), k };
  }
  paintInk() {
    this.inked = [];
    const paths = [];
    if (this.c >= 0 && !this.blank && this.letters && (isFlow() ? this.height : this.scale))
      for (const group of Object.values(Object.groupBy(inks.filter(x => x.c === this.c), x => `${x.s} ${x.g}`))) {
        const raw = this.origin(group[0]);
        if (!raw) continue;
        const boxes = group.map(ink => bounds(ink.p)), at = this.inside(raw, [0, 1, 2, 3].map(i => Math[i < 2 ? 'min' : 'max'](...boxes.map(x => x[i]))));
        group.forEach((ink, i) => {
          const [l, t, r, b] = boxes[i];
          this.inked.push({ ink, at, box: [at.x + l * at.k, at.y + t * at.k, at.x + r * at.k, at.y + b * at.k] });
          paths.push(inkPath(this, ink.color, ink.p, at));
        });
      }
    if (this.live) paths.push(this.live.path);
    this.ink.replaceChildren(...paths);
    this.ink.style.width = isScroll() && this.doc?.documentElement ? this.doc.documentElement.clientWidth + 'px' : ''; // 스크롤 막대는 덮지 않는다.
  }

  /** 지금 쪽에서 처음 보이는 글자의 위치. */
  first() {
    if (!isFlow() || !this.letters.length) return 0;
    const range = this.doc.createRange(), { nodes, starts } = this.letters;
    const isBefore = box => isScroll() ? box.bottom <= 2 : box.right <= 1;
    const lastBox = (node, from, to) => {
      range.setStart(node, from);
      range.setEnd(node, to);
      const boxes = range.getClientRects();
      return boxes[boxes.length - 1];
    };
    let low = 0, high = nodes.length - 1;
    while (low < high) { // 앞쪽에서 끝나지 않는 첫 글
      const middle = (low + high) >> 1;
      let i = middle, box = null;
      while (i <= high && !(box = lastBox(nodes[i], 0, nodes[i].data.length))) i++; // 보이지 않는 빈칸은 건너뛴다.
      if (box && isBefore(box)) low = i + 1; else high = middle;
    }
    if (low >= nodes.length) return this.letters.length;
    const node = nodes[low];
    let from = 0, to = Math.max(0, node.data.length - 1);
    while (from < to) {
      const middle = (from + to) >> 1, box = lastBox(node, middle, middle + 1);
      if (box && isBefore(box)) from = middle + 1; else to = middle;
    }
    return starts[low] + from;
  }

  paint() {
    this.paintInk();
    if (!this.letters?.length || !this.win?.CSS?.highlights) return;
    const paints = {}, add = (name, first, last) => {
      if (last > first && first < this.letters.length) (paints[name] ??= []).push(this.letters.range(first, last));
    };
    for (const mark of marks) if (mark.kind === 'Highlight' && mark.c === this.c) add((mark.memo ? 'memo-' : 'mark-') + mark.color, mark.s, mark.e);
    if (hit?.c === this.c) add('hit', hit.s, hit.e);
    if (said?.c === this.c) add('said', said.s, said.e);
    this.win.CSS.highlights.clear();
    for (const name in paints) this.win.CSS.highlights.set(name, new this.win.Highlight(...paints[name]));
  }
}

function paintCss() {
  const isDark = prefs.theme === 'Dark', isFixed = !isFlow();
  // 쪽 그림 위의 글자는 보이지 않으므로 색을 비치게 칠한다.
  const ink = isFixed ? 'transparent' : '#1f1f1f', alpha = isFixed ? '80' : '';
  let css = `::highlight(hit){background:#ff9f43${alpha};color:${ink}}::highlight(said){background:${isDark ? '#5b6b8c' : '#cfe3ff'}${alpha};color:${isFixed ? 'transparent' : isDark ? '#fff' : '#111'}}::selection{background:#4c9be088}`;
  for (const name in COLORS) css += `::highlight(mark-${name}){background:${COLORS[name]}${alpha};color:${ink}}::highlight(memo-${name}){background:${COLORS[name]}${alpha};color:${ink};text-decoration:underline 2px #d9534f}`;
  return css;
}

// ── 화면 배치 ──

// 글을 놓는 쪽의 가장 큰 너비. 아주 넓은 화면에서 한 줄이 끝없이 길어지지 않게 한다.
const TWO_WIDTH = 1300, ONE_WIDTH = 1100, SCROLL_WIDTH = 1000;
/** 두 쪽 보기에서 가운데의 그늘과 글이 붙지 않게 안쪽에 더 두는 여백. 쪽이 넓을수록 넓다. */
const innerOf = w => Math.round(Math.min(Math.max(w * .1, 48), 110));

const isWide = () => port.clientWidth >= 1000 && port.clientWidth > port.clientHeight * 1.2;

function columns() {
  if (isScroll()) return 1;
  if (prefs.layout === 'Two') return 2;
  if (prefs.layout !== 'Auto' || !isWide()) return 1;
  const page = shown.find(x => x?.w);
  return isFlow() || prefs.fitWidth === false && !(page && page.w > page.h) ? 2 : 1;
}

function sizeOf() {
  // 쪽이 화면보다 커질 수 있을 때만 스크롤 막대를 쓴다.
  port.style.overflow = isFlow() || !prefs.fitWidth && zoom <= 1 ? 'hidden' : 'auto';
  const n = columns(), pw = port.clientWidth, ph = port.clientHeight;
  if (isScroll()) return { n, w: pw, h: ph, margin: [24, 48, 110][prefs.margin] };
  if (!isFlow()) return { n, w: (pw - 24) / n, h: ph - 20 };
  const w = Math.floor(Math.min((pw - (n === 2 ? 12 : 32)) / n, n === 2 ? TWO_WIDTH : ONE_WIDTH));
  // 넓어진 만큼 글이 넓어지도록 여백은 어느 너비부터 더 늘리지 않는다.
  const margin = Math.round(Math.min(w, 780) * [.055, .09, .14][prefs.margin]);
  return { n, w, h: ph - 28, margin, inner: n === 2 ? margin + innerOf(w) : margin };
}

/** 쪽을 왼쪽이나 오른쪽 자리에 놓는다. */
function put(view, side, size) {
  arrange(view, side, size);
  view.paintInk(); // 쪽의 자리와 여백이 정해져야 획의 자리를 안다.
}
function arrange(view, side, size) {
  const { n, w, h } = size, el = view.el;
  el.className = `page ${n === 2 ? side : 'only'}${isFlow() ? '' : ' fixed'}`;
  if (isFlow()) {
    if (!isScroll()) {
      const sides = { left: (el.classList.contains('right') ? size.inner : size.margin) + 'px', right: (el.classList.contains('left') ? size.inner : size.margin) + 'px' };
      for (const part of [view.wrap, view.head, view.foot]) Object.assign(part.style, sides); // 장 제목과 쪽 번호도 글의 가운데에 둔다.
    }
    stage.style.width = isScroll() ? '100%' : w * n + 'px';
    stage.style.height = h + 'px';
    stage.style.top = isScroll() ? 0 : '14px';
    Object.assign(el.style, { left: side === 'right' && n === 2 ? w + 'px' : 0, top: 0, width: w + 'px', height: h + 'px' });
    Object.assign(view.front.style, { left: 0, top: 0, width: '100%', height: '100%' });
    if (isScroll()) view.front.style.boxShadow = 'none'; else view.front.style.boxShadow = '';
  } else {
    const [pw, ph] = view.size, cw = Math.max(w, pw), ch = Math.max(h, ph);
    stage.style.width = cw * n + 'px';
    stage.style.height = Math.max(ch, n === 2 ? parseFloat(stage.style.height) || 0 : 0) + 'px';
    stage.style.top = '10px';
    const left = n === 1 ? (cw - pw) / 2 : side === 'left' ? cw - pw : cw;
    Object.assign(el.style, { left: left + 'px', top: Math.max(0, (h - ph) / 2) + 'px', width: pw + 'px', height: ph + 'px' });
    Object.assign(view.front.style, { left: 0, top: 0, width: '100%', height: '100%', boxShadow: '' });
  }
  Object.assign(view.back.style, { left: 0, top: 0, width: '100%', height: '100%', display: n === 1 ? '' : 'none' });
}

// ── 쪽 옮기기 ──

/** 두 쪽 보기에서 함께 보일 쪽. 읽는 순서로 둘을 돌려주고, 없는 쪽은 null이다. */
function spread(at, n) {
  if (isFlow()) return n === 2 ? [{ c: at.c, p: at.p - at.p % 2 }, { c: at.c, p: at.p - at.p % 2 + 1 }] : [at];
  if (n === 1) return [{ c: at.c, p: 0 }];
  const first = at.c % 2 ? at.c : at.c - 1; // 표지는 혼자 둔다.
  return [first, first + 1].map(c => c >= 0 && c < book.chapters.length ? { c, p: 0 } : null);
}

function spare(c, used) {
  const free = views.filter(x => !shown.includes(x) && !used.includes(x));
  return free.find(x => x.c === c) ?? free.find(x => x.c < 0) ?? free.find(x => !ahead.includes(x)) ?? free[0];
}

/** 보일 쪽을 화면 뒤에 준비한다. */
async function prepare(at, resolve) {
  const size = sizeOf(), used = [];
  const get = async c => {
    const view = spare(c, used);
    used.push(view);
    await view.load(c);
    if (view.c === c && view.style) view.layout(size);
    return view;
  };
  if (resolve) { // 글자 위치나 장의 끝처럼, 장을 펼쳐 봐야 쪽을 알 수 있는 곳
    const view = await get(at.c);
    at = { c: at.c, p: resolve(view) };
    used.length = 0;
  }
  const ready = [];
  for (const one of spread(at, size.n)) {
    if (!one) { ready.push(null); continue; }
    const view = await get(one.c);
    view.show(one.p);
    ready.push(view);
  }
  await Promise.race([Promise.all(ready.map(x => x?.drawn)), sleep(4000)]);
  const sides = size.n === 1 ? ['only'] : book.rtl ? ['right', 'left'] : ['left', 'right'];
  ready.forEach((x, i) => { if (x) put(x, sides[i], size); });
  return { at, ready, size };
}

let ahead = [], turning = null, waiting = 0, queue = Promise.resolve();

/** 옮기는 일은 차례로 한다. 밀려 있으면 넘기는 효과를 줄인다. */
function run(action) {
  waiting++;
  const mine = session;
  return queue = queue.then(() => mine === session ? action() : null).catch(e => post({ type: 'error', text: String(e?.stack ?? e) })).finally(() => waiting--);
}

async function move(at, direction, resolve) {
  hideBar();
  const mine = session, timer = setTimeout(() => busy.hidden = false, 350);
  let next;
  try { next = await prepare(at, resolve); }
  finally {
    clearTimeout(timer);
    busy.hidden = true;
  }
  if (mine !== session) return;
  const old = shown;
  shown = next.ready;
  place = next.at;
  if (direction && prefs.turn && !isScroll() && waiting < 3 && old.length === shown.length) await turn(old, shown, direction, next.size);
  for (const view of views) {
    view.el.classList.remove('moving');
    view.el.classList.toggle('on', shown.includes(view));
    if (!shown.includes(view)) Object.assign(view.el.style, { left: 0, top: 0, width: 0, height: 0 }); // 숨은 쪽이 스크롤 범위를 넓히지 않게 한다.
  }
  port.scrollTop = port.scrollLeft = 0;
  if (isScroll()) shown[0].doc.documentElement.scrollTop = Math.round(place.p * shown[0].height);
  else for (const view of shown) if (isFlow()) view?.settle();
  settled();
  prepareAhead();
}

/** 다음 쪽을 미리 준비해 바로 넘어가게 한다. */
function prepareAhead() {
  const next = step(1), size = sizeOf(), used = [];
  ahead = [];
  if (!next || isScroll()) return;
  for (const one of spread(next, size.n)) {
    if (!one) continue;
    const view = spare(one.c, used);
    used.push(view);
    view.load(one.c).then(() => { if (!shown.includes(view) && view.c === one.c && view.style) view.layout(size); }).catch(() => {});
  }
  ahead = used;
}

/** 종이를 넘긴다. 두 쪽 보기에서는 넘어가는 종이의 뒷면에 다음 쪽이 보인다. */
async function turn(old, now, direction, size) {
  const forward = direction > 0, duration = waiting > 1 ? 180 : 620, easing = 'cubic-bezier(.42,.05,.4,1)';
  const isLeft = forward !== book.rtl; // 종이가 왼쪽으로 넘어가는지
  const animations = [], isPlain = port.offsetWidth === port.clientWidth && port.offsetHeight === port.clientHeight;
  const spin = (view, origin, from, to) => {
    if (!view) return;
    view.el.classList.add('moving');
    view.el.style.transformOrigin = `${origin} center`;
    animations.push(view.el.animate([{ transform: `rotateY(${from}deg)` }, { transform: `rotateY(${to}deg)` }], { duration, easing, fill: 'both' }));
    animations.push(view.shade.animate([{ opacity: Math.abs(from) > 1 ? .4 : 0 }, { opacity: Math.abs(to) > 1 ? .4 : 0 }], { duration, easing, fill: 'both' }));
  };
  const dim = (view, from, to) => { if (view) animations.push(view.shade.animate([{ opacity: from }, { opacity: to }], { duration, easing, fill: 'both' })); };
  for (const view of [...old, ...now]) view?.el.classList.add('on');
  if (size.n === 1) {
    // 한 쪽 보기에서는 묶인 쪽을 축으로 종이가 화면 밖으로 넘어간다.
    const [leaf, under] = forward ? [old[0], now[0]] : [now[0], old[0]], away = book.rtl ? 180 : -180, origin = book.rtl ? 'right' : 'left';
    if (leaf && under) {
      leaf.el.classList.add('moving');
      leaf.el.style.transformOrigin = `${origin} center`;
      const frames = [{ transform: 'rotateY(0deg)', opacity: 1 }, { transform: `rotateY(${away * .75}deg)`, opacity: 1, offset: .75 }, { transform: `rotateY(${away}deg)`, opacity: 0 }];
      animations.push(leaf.el.animate(frames, { duration, easing, fill: 'both', direction: forward ? 'normal' : 'reverse' }));
      dim(under, forward ? .28 : 0, forward ? 0 : .28);
      dim(leaf, forward ? 0 : .3, forward ? .3 : 0);
    }
  } else {
    // 읽는 순서로 [앞, 뒤]. 앞으로 넘기면 지금의 뒤쪽 종이가 넘어가고, 그 뒷면이 다음의 앞쪽이다.
    const [leaf, back] = forward ? [old[1], now[0]] : [old[0], now[1]];
    spin(leaf, isLeft ? 'left' : 'right', 0, isLeft ? -180 : 180);
    spin(back, isLeft ? 'right' : 'left', isLeft ? 180 : -180, 0);
    dim(forward ? now[1] : now[0], .25, 0);
    dim(forward ? old[0] : old[1], 0, .25);
  }
  turning = animations;
  // 넘어가는 종이가 화면 밖으로 나가도 스크롤 막대가 생기지 않게 한다.
  const overflow = port.style.overflow;
  if (isPlain) port.style.overflow = 'hidden';
  await Promise.all(animations.map(x => x.finished)).catch(() => {});
  turning = null;
  port.style.overflow = overflow;
  animations.forEach(x => x.cancel());
}

/** 앞이나 뒤로 한 번 넘긴 자리. 책의 끝이면 null. end는 장의 마지막 쪽이라는 뜻이다. */
function step(direction) {
  if (isFlow()) {
    const n = isScroll() ? 1 : columns(), pages = shown[0]?.pages ?? 1, p = place.p - (n === 2 ? place.p % 2 : 0);
    if (!isScroll()) {
      if (direction > 0 && p + n < pages) return { c: place.c, p: p + n };
      if (direction < 0 && p > 0) return { c: place.c, p: Math.max(0, p - n) };
    }
    const c = place.c + direction;
    return c < 0 || c >= book.chapters.length ? null : { c, p: 0, end: direction < 0 };
  }
  const n = columns(), first = spread(place, n).find(x => x).c, c = direction > 0 ? spread(place, n).findLast(x => x).c + 1 : n === 2 ? Math.max(0, first - 2) : first - 1;
  return c < 0 || c >= book.chapters.length || direction < 0 && first === 0 ? null : { c, p: 0 };
}

function go(direction) {
  if (isScroll()) {
    const root = shown[0].doc.documentElement, most = root.scrollHeight - root.clientHeight;
    if (direction > 0 ? root.scrollTop < most - 3 : root.scrollTop > 3) {
      root.scrollBy({ top: direction * root.clientHeight * .9, behavior: 'smooth' });
      return Promise.resolve();
    }
  }
  return run(() => {
    const next = step(direction);
    if (!next) return post({ type: 'edge', end: direction > 0 });
    return move(next, direction, next.end ? view => isScroll() ? Math.max(0, view.doc.documentElement.scrollHeight / view.height - 1) : view.pages - 1 : null);
  });
}

const compare = (a, b) => a.c - b.c || a.p - b.p;

/** 장과 글자 위치로 간다. */
const goTo = (c, find, isJump = true) => run(async () => {
  if (isJump) remember();
  c = Math.min(Math.max(0, c), book.chapters.length - 1);
  const from = place;
  await move({ c, p: 0 }, isJump && c !== from.c ? c - from.c : 0, find);
});

let backs = [];
function remember() {
  if (!shown.length) return;
  backs.push(locate());
  if (backs.length > 30) backs.shift();
  post({ type: 'backs', count: backs.length });
}

const fragmentPage = (view, id) => {
  const target = id && (view.doc.getElementById(id) ?? view.doc.getElementsByName(id)[0]);
  if (!target || !isFlow()) return 0;
  const root = view.doc.documentElement, box = target.getClientRects()[0] ?? target.getBoundingClientRect();
  return isScroll() ? (box.top + root.scrollTop) / view.height : Math.min(view.pages - 1, Math.max(0, Math.floor((box.left + root.scrollLeft + 2) / view.stride)));
};

/** 저장할 위치. 글자 위치가 우선이고, 그림뿐인 장은 비율로 찾는다. */
function locate() {
  const view = shown.find(x => x);
  if (!isFlow()) return { c: view.c, o: 0, f: 0 };
  return { c: view.c, o: view.first(), f: isScroll() ? scrolled(view) : view.p / view.pages };
}
const scrolled = view => view.doc.documentElement.scrollTop / Math.max(1, view.doc.documentElement.scrollHeight);

const restore = at => view => {
  if (!isFlow()) return 0;
  const byRatio = isScroll() ? at.f * view.doc.documentElement.scrollHeight / view.height : Math.round(at.f * view.pages);
  if (!view.letters.length) return byRatio;
  // 글이 없는 쪽은 바로 뒤의 글과 위치가 같다. 비율로 찾은 쪽도 같은 위치이면 그 쪽이 맞다.
  if (!isScroll() && byRatio < view.pages) {
    view.show(byRatio);
    if (view.first() === at.o) return byRatio;
  }
  return view.pageOf(at.o);
};

/** 책 전체에서의 비율로 간다. */
function seek(ratio) {
  if (!isFlow()) return goTo(Math.round(ratio * (book.chapters.length - 1)), null);
  const at = ratio * total;
  let c = before.findLastIndex(x => x <= at);
  c = Math.min(Math.max(0, c), book.chapters.length - 1);
  const inside = (at - before[c]) / book.chapters[c].weight;
  return goTo(c, view => isScroll() ? inside * view.doc.documentElement.scrollHeight / view.height : Math.min(view.pages - 1, Math.floor(inside * view.pages)));
}

// ── 지금 위치 알리기 ──

/** 장의 첫 제목. 제목이 없는 장은 앞에서 이어지는 제목이다. */
const titleOf = c => (headings.find(x => x.c === c) ?? headings.findLast(x => x.c >= 0 && x.c < c))?.title ?? '';

/** 쪽이 들어 있는 제목의 번호. */
function headingAt(view, p) {
  let found = headings.findLastIndex(x => x.c >= 0 && x.c < view.c);
  headings.forEach((x, i) => { if (x.c === view.c && fragmentPage(view, x.fragment) <= p) found = i; });
  return found;
}

function settled() {
  const first = shown.find(x => x), last = shown.findLast(x => x && !x.blank), at = locate();
  let progress, isEnd, text;
  if (isFlow()) {
    const inside = isScroll() ? Math.min(1, scrolled(first) + first.height / Math.max(1, first.doc.documentElement.scrollHeight)) : (last.p + 1) / last.pages;
    isEnd = first.c === book.chapters.length - 1 && inside > .995;
    progress = (before[first.c] + inside * book.chapters[first.c].weight) / total;
    text = isScroll() ? `${first.c + 1} / ${book.chapters.length}장` : `이 장 ${first.p + 1}${last !== first ? `-${last.p + 1}` : ''} / ${first.pages}쪽`;
  } else {
    isEnd = last.c === book.chapters.length - 1;
    progress = (last.c + 1) / book.chapters.length;
    text = `${first.c + 1}${last !== first ? `-${last.c + 1}` : ''} / ${book.chapters.length}쪽`;
  }
  const end = isFlow() && !isScroll() && last.p + 1 < last.pages ? last.letters.length && endOf(last) : Infinity;
  const isHere = mark => mark.kind === 'Bookmark' && mark.c >= first.c && mark.c <= last.c && (!isFlow() || mark.s >= at.o && mark.s < end);
  const here = marks.filter(isHere);
  shown.forEach(x => { if (x) x.ribbon.hidden = true; });
  if (here.length) (shown.findLast(x => x)).ribbon.hidden = false;
  const heading = headingAt(first, isScroll() ? scrolled(first) * first.pages + .5 : last.p);
  post({ type: 'place', c: at.c, o: at.o, f: at.f, progress: isEnd ? 1 : progress, from: isFlow() ? (before[first.c] + (isScroll() ? scrolled(first) : first.p / first.pages) * book.chapters[first.c].weight) / total : first.c / book.chapters.length, text, isEnd, heading,
    bookmarks: here.map(x => x.id), snippet: snippet(first, at.o) });
}

/** 이 쪽 다음 쪽의 첫 글자. */
function endOf(view) {
  const root = view.doc.documentElement, now = root.scrollLeft;
  root.scrollLeft = Math.round((view.p + 1) * view.stride);
  const end = view.first();
  root.scrollLeft = now;
  return end;
}

const snippet = (view, offset) => view.letters?.length ? view.letters.text(offset, offset + 160).replace(/\s+/g, ' ').trim().slice(0, 80) : '';

// ── 입력 ──

let wheel = 0, wheelAt = 0;

function onKey(e) {
  if (!note.hidden) return;
  const key = (e.ctrlKey ? 'Ctrl+' : '') + (e.shiftKey ? 'Shift+' : '') + e.key;
  const ahead = book?.rtl ? -1 : 1, isZoomed = !isScroll() && port.scrollHeight > port.clientHeight + 2;
  const actions = {
    ArrowRight: () => go(ahead), ArrowLeft: () => go(-ahead), PageDown: () => go(1), PageUp: () => go(-1), ' ': () => go(1), 'Shift+ ': () => go(-1), Enter: () => go(1),
    ArrowDown: () => isZoomed ? port.scrollBy(0, 80) : isScroll() ? shown[0].win.scrollBy(0, 80) : go(1), ArrowUp: () => isZoomed ? port.scrollBy(0, -80) : isScroll() ? shown[0].win.scrollBy(0, -80) : go(-1),
    Home: () => goTo(0, () => 0), End: () => goTo(book.chapters.length - 1, view => view.pages - 1),
  };
  if (!book) return;
  if (key === 'Escape' && !bar.hidden) hideBar();
  else if (actions[key]) actions[key]();
  else if (key === 'Ctrl+c') copySelection();
  else if (/^(Escape|F\d+|Ctrl\+[a-z0=+\-]|\+|-)$/i.test(key)) post({ type: 'key', key });
  else return;
  e.preventDefault();
}

function onWheel(e) {
  if (!book) return;
  post({ type: 'active' });
  if (e.ctrlKey) {
    e.preventDefault();
    post({ type: 'key', key: e.deltaY < 0 ? '+' : '-' });
    return;
  }
  if (isScroll()) {
    const root = shown[0]?.doc.documentElement;
    if (!root || (e.deltaY > 0 ? root.scrollTop + root.clientHeight < root.scrollHeight - 3 : root.scrollTop > 3)) {
      if (e.view === window) root?.scrollBy(0, e.deltaY); // 펜을 켜면 입력을 받는 판이 글을 덮고 있다.
      return void (wheel = 0);
    }
  } else if (e.deltaY > 0 ? port.scrollTop + port.clientHeight < port.scrollHeight - 2 : port.scrollTop > 2) {
    if (e.view !== window) port.scrollBy(0, e.deltaY); // 확대한 쪽 안에서 굴렸다.
    return;
  }
  e.preventDefault();
  if (e.timeStamp - wheelAt > 250) wheel = 0;
  wheelAt = e.timeStamp;
  wheel += e.deltaY;
  if (Math.abs(wheel) < 60 || waiting) return;
  go(wheel > 0 ? 1 : -1);
  wheel = 0;
}

function listen(view) {
  const doc = view.doc;
  doc.addEventListener('keydown', onKey);
  doc.addEventListener('wheel', onWheel, { passive: false });
  doc.addEventListener('contextmenu', e => e.preventDefault());
  doc.addEventListener('dragstart', e => e.preventDefault());
  doc.addEventListener('pointerdown', e => {
    hideBar();
    post({ type: 'active' });
    startRub(view, ...fromDoc(view, e));
  });
  doc.addEventListener('pointermove', e => { if (e.buttons) rub(view, ...fromDoc(view, e)); });
  doc.addEventListener('pointerup', () => setTimeout(() => onSelect(view), 0));
  doc.addEventListener('click', e => onClick(view, e));
  doc.addEventListener('submit', e => e.preventDefault());
  let timer = 0;
  doc.addEventListener('scroll', () => {
    if (!isScroll()) return view.stride && view.settle(); // 글을 끌어 고르다가 쪽이 어긋나지 않게 한다.
    if (shown[0] !== view) return;
    view.paintInk();
    hideBar();
    clearTimeout(timer);
    timer = setTimeout(() => { if (book && isScroll() && shown[0] === view && !waiting) settled(); }, 200);
  });
}

function onClick(view, e) {
  const link = e.target.closest?.('a');
  if (link) {
    e.preventDefault();
    const href = link.getAttribute('href') ?? link.getAttributeNS('http://www.w3.org/1999/xlink', 'href');
    if (href) follow(view, href);
    return;
  }
  if (rubbed) return;
  if (!view.win.getSelection().isCollapsed || performance.now() - usedAt < 300) return;
  const mark = markAt(view, e.clientX, e.clientY);
  if (mark) {
    if (tool === 'Eraser') return post({ type: 'unmark', id: mark.id });
    openBar(view, view.letters.range(mark.s, mark.e), mark);
    if (tool === 'Memo') openNote();
    return;
  }
  if (isScroll() || tool === 'Eraser') return; // 지우려다 빗나가도 쪽이 넘어가지 않게 한다.
  const frame = view.frame.getBoundingClientRect(), x = frame.left + e.clientX * frame.width / view.frame.offsetWidth, ratio = x / innerWidth;
  if (ratio < .3) go(book.rtl ? 1 : -1);
  else if (ratio > .7) go(book.rtl ? -1 : 1);
  else post({ type: 'middle' });
}

function follow(view, href) {
  let target;
  try { target = new URL(href, view.frame.src); } catch { return; }
  if (!target.href.startsWith(book.base)) {
    if (/^https?:$/.test(target.protocol)) post({ type: 'link', url: target.href });
    return;
  }
  const path = decodeURIComponent(target.href.slice(book.base.length).split(/[?#]/)[0]).toLowerCase(), id = decodeURIComponent(target.hash.slice(1));
  let c = book.chapters.findIndex(x => x.path.toLowerCase() === path);
  // FB2의 각주처럼 다른 장에 있는 자리를 이름만으로 가리키기도 한다.
  if (c === view.c && id && !view.doc.getElementById(id)) return findId(id);
  if (c >= 0) goTo(c, x => fragmentPage(x, id));
}

async function findId(id) {
  for (let c = 0; c < book.chapters.length; c++)
    if ((await parse(c)).getElementById(id)) return goTo(c, x => fragmentPage(x, id));
}

document.addEventListener('keydown', onKey);
port.addEventListener('wheel', onWheel, { passive: false });
document.addEventListener('contextmenu', e => { if (e.target.localName !== 'textarea') e.preventDefault(); });
port.addEventListener('click', e => {
  if (e.target !== port && e.target !== stage || !book || isScroll() || tool === 'Ink' || tool === 'Eraser') return;
  hideBar();
  go((e.clientX < innerWidth / 2) === book.rtl ? 1 : -1);
});

// ── 펜과 지우개 (R119) ──

let rubbed = false, rubAt = null;
const fromDoc = (view, e) => {
  const [left, top] = view.inset, k = isFlow() ? 1 : view.scale;
  return [left + e.clientX * k, top + e.clientY * k];
};
/** 쪽 밖으로 끌면 쪽의 끝에서 멈춘다. */
const fromPage = (view, e) => {
  const box = view.front.getBoundingClientRect(), keep = (x, most) => Math.min(Math.max(INK_WIDTH, x), most - INK_WIDTH);
  return [keep(e.clientX - box.left, box.width), keep(e.clientY - box.top, box.height)];
};

function inkPath(view, color, p, { x, y, k }) {
  const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
  // 만화의 그림은 어두운 배경에서도 그대로 밝다.
  path.setAttribute('stroke', (INKS[color] ?? INKS.black)[prefs.theme === 'Dark' && (isFlow() || view.picture) ? 1 : 0]);
  path.setAttribute('stroke-width', INK_WIDTH);
  path.setAttribute('transform', `translate(${x} ${y}) scale(${k})`);
  path.setAttribute('d', curve(p));
  return path;
}

/** 획의 [왼쪽, 위, 오른쪽, 아래]. */
function bounds(p) {
  const box = [Infinity, Infinity, -Infinity, -Infinity];
  for (let i = 0; i < p.length; i += 2) [box[0], box[1], box[2], box[3]] = [Math.min(box[0], p[i]), Math.min(box[1], p[i + 1]), Math.max(box[2], p[i]), Math.max(box[3], p[i + 1])];
  return box;
}

/** 점 사이를 부드럽게 잇는다. */
function curve(p) {
  let d = `M${p[0]} ${p[1]}`;
  if (p.length < 4) return d + 'l.01 0';
  for (let i = 2; i < p.length - 2; i += 2) d += `Q${p[i]} ${p[i + 1]} ${(p[i] + p[i + 2]) / 2} ${(p[i + 1] + p[i + 3]) / 2}`;
  return d + `L${p[p.length - 2]} ${p[p.length - 1]}`;
}

function listenInk(view) {
  const round = x => Math.round(x * 10) / 10;
  const end = e => {
    const live = view.live;
    if (live?.pointer !== e.pointerId) return;
    view.live = null;
    const { s, g, p, color, c } = live;
    const text = isFlow() && g == null ? view.letters.text(s, s + 120).replace(/\s+/g, ' ').trim().slice(0, 80) : '';
    inks.push({ id: 0, c, s, g, color, p });
    view.paintInk();
    post({ type: 'ink', c, s, color, text, path: JSON.stringify({ g, p }), progress: (before[c] + (view.letters?.length ? s / view.letters.length : 0) * book.chapters[c].weight) / total });
  };
  view.ink.addEventListener('pointerdown', e => {
    if (tool !== 'Ink' || view.live || waiting || view.blank || !view.letters || e.button !== 0 && !(e.buttons & 32)) return;
    e.preventDefault();
    hideBar();
    post({ type: 'active' });
    view.ink.setPointerCapture(e.pointerId);
    const [x, y] = fromPage(view, e);
    if (e.buttons & 32) return startRub(view, x, y, true); // 터치펜의 지우개 쪽
    const where = view.anchor(x, y), at = view.inked.find(({ ink }) => ink.s === where.s && ink.g === where.g)?.at ?? view.origin(where);
    if (!at) return;
    const p = [round((x - at.x) / at.k), round((y - at.y) / at.k)];
    view.live = { ...where, c: view.c, at, p, color: inkColor, pointer: e.pointerId, path: inkPath(view, inkColor, p, at) };
    view.ink.append(view.live.path);
  });
  view.ink.addEventListener('pointermove', e => {
    if (e.buttons & 32) return rub(view, ...fromPage(view, e), true);
    const live = view.live;
    if (live?.pointer !== e.pointerId) return;
    const moves = e.getCoalescedEvents?.() ?? [];
    for (const move of moves.length ? moves : [e]) {
      const [x, y] = fromPage(view, move), { at, p } = live, [nx, ny] = [round((x - at.x) / at.k), round((y - at.y) / at.k)];
      if (Math.hypot(nx - p[p.length - 2], ny - p[p.length - 1]) * at.k >= 1.2) p.push(nx, ny);
    }
    live.path.setAttribute('d', curve(live.p));
  });
  view.ink.addEventListener('pointerup', end);
  view.ink.addEventListener('pointercancel', end);
  // 글이 없는 여백에 쓴 획도 지운다.
  view.front.addEventListener('pointerdown', e => startRub(view, ...fromPage(view, e)));
  view.front.addEventListener('pointermove', e => { if (e.buttons) rub(view, ...fromPage(view, e)); });
}

function startRub(view, x, y, isForced = false) {
  if (!isForced && tool !== 'Eraser') return void (rubbed = false);
  rubbed = false;
  rubAt = null;
  rub(view, x, y, isForced);
}

/** 지나간 자리의 획을 지운다. */
function rub(view, x, y, isForced = false) {
  if (!isForced && tool !== 'Eraser') return;
  const from = rubAt ?? [x, y], steps = Math.ceil(Math.hypot(x - from[0], y - from[1]) / 6) || 1, gone = new Set();
  rubAt = [x, y];
  for (const { ink, at, box } of view.inked) {
    for (let i = 0; i <= steps && !gone.has(ink); i++) {
      const [qx, qy] = [from[0] + (x - from[0]) * i / steps, from[1] + (y - from[1]) * i / steps];
      if (qx < box[0] - 8 || qx > box[2] + 8 || qy < box[1] - 8 || qy > box[3] + 8) continue;
      if (distance(ink.p, (qx - at.x) / at.k, (qy - at.y) / at.k) * at.k <= 8) gone.add(ink);
    }
  }
  if (!gone.size) return;
  rubbed = true;
  inks = inks.filter(ink => !gone.has(ink));
  views.forEach(one => one.paintInk());
  post({ type: 'unink', ids: [...gone].map(ink => ink.id) });
}

/** 점에서 획까지의 거리. */
function distance(p, x, y) {
  let least = Math.hypot(x - p[0], y - p[1]);
  for (let i = 2; i < p.length; i += 2) {
    const [ax, ay, dx, dy] = [p[i - 2], p[i - 1], p[i] - p[i - 2], p[i + 1] - p[i - 1]], t = Math.min(1, Math.max(0, ((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy || 1)));
    least = Math.min(least, Math.hypot(x - ax - t * dx, y - ay - t * dy));
  }
  return least;
}

const readInks = items => items.map(({ path, ...x }) => ({ ...x, ...JSON.parse(path) }));

// ── 고른 글: 형광펜, 메모, 복사 ──

let chosen = null, noticeTimer = 0;
/** 켜 둔 읽기 도구(R118, R119): None, Pen, Ink, Memo, Eraser. */
let tool = 'None', penColor = 'yellow', inkColor = 'red', usedAt = -1000;

/** 마우스 모양으로 켜 둔 도구를 알린다. */
function pointAs(view) {
  const draw = (body, x, y) => `url("data:image/svg+xml,${encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" width="28" height="28" stroke="#333" stroke-width="1.5" stroke-linejoin="round">${body}</svg>`)}") ${x} ${y}, text`;
  const shape = {
    Pen: () => draw(`<path fill="#fff" d="M9 16 20 5l4 4-11 11z"/><path fill="${COLORS[penColor]}" d="M9 16l4 4-3 3-6 1 2-5z"/>`, 4, 24),
    Memo: () => draw('<path fill="#fff3b0" d="M4 4h18v13l-5 5H4z"/><path fill="none" d="M8 9h10M8 13h8"/>', 4, 4),
    Eraser: () => draw('<path fill="#ffb8d1" d="M4 18 15 7l7 7-9 9H9z"/><path fill="none" d="M9 13l7 7"/>', 7, 21),
  }[tool];
  view.ink.style.cursor = tool === 'Ink' ? draw(`<path fill="#fff" d="M7 17 19 5l4 4-12 12z"/><path fill="${INKS[inkColor][0]}" d="M7 17l4 4-7 3z"/>`, 4, 24) : '';
  if (view.doc?.documentElement) view.doc.documentElement.style.cursor = shape ? shape() : '';
}

function markAt(view, x, y) {
  if (!view.letters?.length) return null;
  const spot = view.doc.caretPositionFromPoint(x, y);
  if (!spot || spot.offsetNode.nodeType !== 3) return null;
  const at = view.letters.offsetOf(spot.offsetNode, spot.offset);
  const mark = marks.find(m => m.kind === 'Highlight' && m.c === view.c && at >= m.s && at <= m.e);
  // 글이 없는 여백을 눌러도 가까운 글자가 잡히므로 실제로 그 위인지 본다.
  return mark && [...view.letters.range(mark.s, mark.e).getClientRects()].some(b => x >= b.left - 1 && x <= b.right + 1 && y >= b.top - 1 && y <= b.bottom + 1) ? mark : null;
}

function onSelect(view) {
  const selection = view.win?.getSelection();
  if (rubbed) return selection?.removeAllRanges(); // 획을 지우려고 끈 것이므로 그 아래의 형광펜은 남긴다.
  if (!selection || selection.isCollapsed || !selection.rangeCount || !view.letters?.length) return;
  const range = selection.getRangeAt(0);
  let s = view.letters.offsetOf(range.startContainer, range.startOffset), e = view.letters.offsetOf(range.endContainer, range.endOffset);
  if (s < 0 || e <= s) return;
  const text = view.letters.text(s, e);
  s += text.length - text.trimStart().length;
  e -= text.length - text.trimEnd().length;
  if (e <= s) return;
  if (tool === 'None') return openBar(view, view.letters.range(s, e), null, s, e);
  usedAt = performance.now();
  const inside = marks.filter(m => m.kind === 'Highlight' && m.c === view.c && m.s < e && m.e > s);
  if (tool === 'Eraser') {
    selection.removeAllRanges();
    inside.forEach(m => post({ type: 'unmark', id: m.id }));
    return;
  }
  // 이미 칠한 곳을 똑같이 다시 고르면 겹쳐 칠하지 않고 그 표시를 바꾼다.
  const same = inside.find(m => m.s === s && m.e === e) ?? null;
  openBar(view, view.letters.range(s, e), same, s, e);
  if (tool === 'Memo') openNote(); else saveMark(penColor, same?.memo ?? '');
}

function openBar(view, range, mark, s = mark.s, e = mark.e) {
  chosen = { view, c: view.c, s, e, text: view.letters.text(s, e).replace(/\s+/g, ' ').trim(), mark };
  bar.replaceChildren();
  const add = (label, action, className) => {
    const button = document.createElement('button');
    if (className) button.className = className; else button.textContent = label;
    button.title = label;
    button.setAttribute('aria-label', label);
    button.onclick = action;
    bar.append(button);
    return button;
  };
  for (const color in COLORS) add(`형광펜 ${COLOR_NAMES[color]}`, () => saveMark(color, mark?.memo ?? ''), 'color' + (mark?.color === color ? ' now' : '')).style.background = COLORS[color];
  add(mark?.memo ? '메모 보기' : '메모', openNote);
  add('복사', () => { post({ type: 'copy', text: chosen.text }); hideBar(); });
  if (mark) add('지우기', () => { post({ type: 'unmark', id: mark.id }); hideBar(); });
  else add('여기부터 읽어주기', () => { const at = chosen; hideBar(); speak(at.c, at.s); });
  bar.hidden = false;
  const frame = view.frame.getBoundingClientRect(), scale = frame.width / view.frame.offsetWidth;
  const boxes = [...range.getClientRects()].filter(b => b.right > 0 && b.left < view.frame.offsetWidth), box = boxes[boxes.length - 1] ?? range.getBoundingClientRect(), top = boxes[0] ?? box;
  const x = frame.left + (box.left + box.right) / 2 * scale - bar.offsetWidth / 2;
  let y = frame.top + box.bottom * scale + 10;
  if (y + bar.offsetHeight > innerHeight - 6) y = Math.max(6, frame.top + top.top * scale - bar.offsetHeight - 10);
  bar.style.left = Math.min(Math.max(8, x), innerWidth - bar.offsetWidth - 8) + 'px';
  bar.style.top = y + 'px';
}

function hideBar() {
  bar.hidden = note.hidden = true;
}

function saveMark(color, memo) {
  const { c, s, e, text, mark, view } = chosen;
  if (mark) post({ type: 'change', id: mark.id, color, memo });
  else post({ type: 'mark', c, s, e, text, color, memo, progress: (before[c] + (view.letters.length ? s / view.letters.length : 0) * book.chapters[c].weight) / total });
  view.win.getSelection().removeAllRanges();
  hideBar();
}

function openNote() {
  const area = note.querySelector('textarea');
  area.value = chosen.mark?.memo ?? '';
  note.style.left = Math.min(parseFloat(bar.style.left), innerWidth - 330) + 'px';
  note.style.top = Math.max(6, Math.min(parseFloat(bar.style.top), innerHeight - 200)) + 'px';
  bar.hidden = true;
  note.hidden = false;
  area.focus();
}
$('note-cancel').onclick = hideBar;
$('note-save').onclick = () => saveMark(chosen.mark?.color ?? penColor, note.querySelector('textarea').value.trim());
note.addEventListener('keydown', e => {
  if (e.key === 'Escape') hideBar();
  else if (e.key === 'Enter' && e.ctrlKey) $('note-save').click();
  e.stopPropagation();
});

function copySelection() {
  for (const view of shown) {
    const selection = view?.win.getSelection();
    if (selection && !selection.isCollapsed) return post({ type: 'copy', text: isFlow() ? selection.toString() : chosen?.text ?? selection.toString() });
  }
}

// ── 책 전체에서 찾기 ──

/** 화면과 같은 글을 화면에 띄우지 않고 읽는다. */
async function parse(c) {
  const path = book.chapters[c].path;
  // PDF의 글자는 쪽과 따로 있다.
  const text = await (await fetch(!isFlow() && /^p\/\d+\.html$/.test(path) ? url(path.replace(/^p\/(\d+)\.html$/, 't/$1')) : url(path))).text();
  return new DOMParser().parseFromString(text, 'text/html');
}

let searching = 0;
async function search(words) {
  const mine = ++searching, opened = session, wanted = words.toLowerCase().replace(/\s+/g, ''), most = 500;
  hit = null;
  views.forEach(x => x.paint());
  if (!wanted) return;
  let found = 0;
  for (let c = 0; c < book.chapters.length && found < most; c++) {
    let items = [];
    try {
      const letters = new Letters((await parse(c)).body), all = letters.text(0, letters.length);
      // 띄어쓰기와 줄바꿈은 무시하고 찾는다.
      const plain = [], at = [];
      for (let i = 0; i < all.length; i++) if (!/\s/.test(all[i])) { plain.push(all[i].toLowerCase()[0]); at.push(i); }
      const joined = plain.join('');
      for (let i = joined.indexOf(wanted); i >= 0 && found < most; i = joined.indexOf(wanted, i + wanted.length)) {
        const s = at[i], e = at[i + wanted.length - 1] + 1, clean = x => x.replace(/\s+/g, ' ');
        items.push({ c, s, e, before: clean(all.slice(Math.max(0, s - 24), s)), text: clean(all.slice(s, e)), after: clean(all.slice(e, e + 40)), title: titleOf(c), progress: (before[c] + s / all.length * book.chapters[c].weight) / total });
        found++;
      }
    } catch { items = []; }
    if (mine !== searching || opened !== session) return;
    if (items.length || c % 10 === 9) post({ type: 'hits', words, items, done: (c + 1) / book.chapters.length });
    if (c % 5 === 4) await sleep(0);
  }
  post({ type: 'hits', words, items: [], done: 1, isLimited: found >= most });
}

// ── 소리 내어 읽기 ── 이 PC에 설치된 음성만 쓴다. 온라인 음성은 글을 밖으로 보낸다.

const voices = () => speechSynthesis.getVoices().filter(x => x.localService);
speechSynthesis.onvoiceschanged = () => post({ type: 'voices', names: voices().map(x => x.name) });

let speaking = 0;
async function speak(c, offset) {
  const mine = ++speaking, opened = session;
  speechSynthesis.cancel();
  const voice = voices().find(x => x.name === prefs.voice) ?? voices().find(x => x.lang.startsWith('ko')) ?? voices()[0];
  if (!voice) return post({ type: 'speech', state: 'none' });
  post({ type: 'speech', state: 'on' });
  const alive = () => mine === speaking && opened === session;
  for (; c < book.chapters.length && alive(); c++, offset = 0) {
    const letters = new Letters((await parse(c)).body), text = letters.text(0, letters.length);
    const sentence = /[^.!?。！？\n]+[.!?。！？]*["'”’」』)]*\s*|\n+/g;
    sentence.lastIndex = offset;
    for (let part; alive() && (part = sentence.exec(text));) {
      const spoken = part[0].replace(/\s+/g, ' ').trim();
      if (!/[\p{L}\p{N}]/u.test(spoken)) continue;
      const s = part.index, e = s + part[0].trimEnd().length;
      said = { c, s, e };
      await reveal(c, s);
      if (!alive()) return;
      views.forEach(x => x.paint());
      post({ type: 'active' });
      await new Promise(done => {
        const words = new SpeechSynthesisUtterance(spoken.slice(0, 1000));
        Object.assign(words, { voice, lang: voice.lang, rate: prefs.voiceRate, onend: done, onerror: done });
        speechSynthesis.speak(words);
      });
    }
  }
  if (alive()) stopSpeaking();
}

/** 읽을 글이 보이지 않으면 그 쪽으로 넘긴다. */
async function reveal(c, offset) {
  const view = shown.find(x => x?.c === c);
  if (view && !isFlow()) return;
  if (view) {
    const p = view.pageOf(offset);
    if (isScroll()) {
      const top = p - view.doc.documentElement.scrollTop / view.height;
      if (top < 0 || top > .85) view.doc.documentElement.scrollTo({ top: (p - .1) * view.height, behavior: 'smooth' });
      return;
    }
    if (shown.some(x => x?.c === c && x.p === p)) return;
    return run(() => move({ c, p }, compare({ c, p }, place)));
  }
  return run(() => move({ c, p: 0 }, compare({ c, p: 0 }, place), x => x.pageOf(offset)));
}

function stopSpeaking() {
  speaking++;
  speechSynthesis.cancel();
  said = null;
  views.forEach(x => x.paint());
  post({ type: 'speech', state: 'off' });
}

// ── 앱과 주고받기 ──

function applyTheme() {
  document.documentElement.dataset.theme = prefs.theme;
}

/** 보던 자리를 지키며 다시 배치한다. */
const refresh = () => run(async () => {
  if (!shown.length) return;
  const at = locate();
  await move({ c: at.c, p: 0 }, 0, restore(at));
});

let resized = 0;
new ResizeObserver(() => {
  clearTimeout(resized);
  resized = setTimeout(() => { if (book && port.clientWidth > 50) refresh(); }, 120);
}).observe(port);

const commands = {
  open(x) {
    commands.close();
    book = x.book;
    prefs = x.prefs;
    marks = x.marks;
    inks = readInks(x.inks);
    before = [];
    total = 0;
    for (const chapter of book.chapters) {
      before.push(total);
      total += chapter.weight;
    }
    applyTheme();
    views = Array.from({ length: 5 }, () => new View());
    const at = x.place ?? { c: 0, o: 0, f: 0 };
    run(async () => {
      await move({ c: Math.min(at.c, book.chapters.length - 1), p: 0 }, 0, restore(at));
      if (columns() !== shown.length) refresh(); // 가로로 넓은 쪽은 펼쳐 봐야 안다.
      focus();
      post({ type: 'voices', names: voices().map(y => y.name) });
    });
  },
  close() {
    session++;
    searching++;
    speaking++;
    speechSynthesis.cancel();
    turning?.forEach(x => x.cancel());
    queue = Promise.resolve();
    waiting = 0;
    hideBar();
    busy.hidden = true;
    stage.replaceChildren();
    stage.style.height = '';
    views = shown = ahead = [];
    headings = [];
    marks = [];
    inks = [];
    backs = [];
    place = { c: 0, p: 0 };
    zoom = 1;
    document.body.dataset.tool = tool = 'None';
    book = hit = said = chosen = null;
    $('notice').hidden = true;
  },
  /** 책을 밀어내지 않게 책 위에 잠깐 띄운다. */
  notice(x) {
    $('notice').textContent = x.text;
    $('notice').hidden = !x.text;
    clearTimeout(noticeTimer);
    noticeTimer = setTimeout(() => $('notice').hidden = true, 4500);
  },
  headings(x) {
    headings = x.items;
    if (shown.length) run(() => { shown.forEach(y => y?.show(y.blank ? y.pages : y.p)); settled(); });
  },
  prefs(x) {
    prefs = x.prefs;
    applyTheme();
    refresh();
  },
  direction(x) {
    book.rtl = x.rtl;
    refresh();
  },
  zoom(x) {
    zoom = x.value;
    refresh();
  },
  /** 읽기 도구를 바꾼다. */
  tool(x) {
    [tool, penColor, inkColor] = [x.name, x.color, x.ink];
    document.body.dataset.tool = tool;
    hideBar();
    for (const view of views) if (view.c >= 0) pointAs(view);
    if ((tool === 'Pen' || tool === 'Memo') && shown.length && !shown.some(y => y?.letters?.length)) commands.notice({ text: '이 쪽에는 고를 수 있는 글이 없어 형광펜과 메모를 쓸 수 없습니다.' });
  },
  marks(x) {
    marks = x.items;
    views.forEach(y => y.paint());
    if (shown.length) run(settled);
  },
  inks(x) {
    inks = readInks(x.items);
    views.forEach(y => y.paintInk());
  },
  next: () => go(1),
  previous: () => go(-1),
  seek: x => seek(x.ratio),
  heading(x) { goTo(headings[x.index].c, view => fragmentPage(view, headings[x.index].fragment)); },
  show(x) {
    hit = x.isHit ? { c: x.c, s: x.s, e: x.e } : null;
    const g = inks.find(y => y.id === x.ink)?.g ?? 0; // 글이 없는 쪽에 쓴 메모
    goTo(x.c, view => view.pageOf(x.s) + g).then(() => views.forEach(y => y.paint()));
  },
  back() {
    const at = backs.pop();
    post({ type: 'backs', count: backs.length });
    if (at) goTo(at.c, restore(at), false);
  },
  search: x => search(x.words),
  speak() {
    const at = locate();
    speak(at.c, at.o);
  },
  silence: stopSpeaking,
  focus() { focus(); },
};

window.chrome.webview.addEventListener('message', e => {
  if (book || e.data.type === 'open') commands[e.data.type](e.data);
});
post({ type: 'ready' });
