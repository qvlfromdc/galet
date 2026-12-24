// Moteur de scènes de Galet : lit scene.pkg et dessine la scène avec la carte graphique (WebGL 2).
// Images, effets de l'auteur, textes et scripts, particules, personnages articulés. Aucun accès à Internet.
'use strict';
(function () {
  window.galetReady = false;
  window.galetNotes = [];
  function note(text) { if (window.galetNotes.length < 60 && window.galetNotes.indexOf(text) < 0) window.galetNotes.push(text); }

  // ================================================================== Vecteurs (aussi utilisés par les scripts des scènes)

  function num(v, d) { v = typeof v === 'number' ? v : typeof v === 'boolean' ? +v : parseFloat(v); return isFinite(v) ? v : d === undefined ? 0 : d; }
  function makeVec(keys) {
    function V(a, b, c, d) {
      if (!(this instanceof V)) return new V(a, b, c, d);
      var src = null;
      if (typeof a === 'string') src = a.trim().split(/[\s,]+/).map(Number);
      else if (Array.isArray(a)) src = a;
      else if (a && typeof a === 'object') { src = keys.map(function (k) { return a[k]; }); if (typeof b === 'number') src[keys.indexOf('z')] = b; }
      var args = src || [a, b, c, d], one = src ? src.length === 1 : arguments.length === 1;
      for (var i = 0; i < keys.length; i++) this[keys[i]] = num(one ? args[0] : args[i], 0);
    }
    var p = V.prototype;
    function each(f) { return function (o) { var r = new V(0), s = typeof o === 'object' && o !== null; for (var i = 0; i < keys.length; i++) r[keys[i]] = f(this[keys[i]], s ? num(o[keys[i]], 0) : o); return r; }; }
    p.add = each(function (a, b) { return a + b; }); p.subtract = each(function (a, b) { return a - b; });
    p.multiply = each(function (a, b) { return a * b; }); p.divide = each(function (a, b) { return a / b; });
    p.min = each(Math.min); p.max = each(Math.max);
    p.abs = each(Math.abs); p.floor = each(Math.floor); p.ceil = each(Math.ceil); p.round = each(Math.round); p.sign = each(Math.sign);
    p.negate = function () { return this.multiply(-1); };
    p.copy = function () { var r = new V(0), t = this; keys.forEach(function (k) { r[k] = t[k]; }); return r; };
    p.dot = function (o) { var s = 0, t = this; keys.forEach(function (k) { s += t[k] * o[k]; }); return s; };
    p.lengthSqr = function () { return this.dot(this); };
    p.length = function () { return Math.sqrt(this.dot(this)); };
    p.distance = function (o) { return this.subtract(o).length(); };
    p.normalize = function () { var l = this.length(); return l > 0 ? this.divide(l) : this.copy(); };
    p.mix = function (o, t) { return this.add(new V(o).subtract(this).multiply(t)); };
    p.equals = function (o) { var t = this; return !!o && keys.every(function (k) { return t[k] === o[k]; }); };
    p.toArray = function () { var t = this; return keys.map(function (k) { return t[k]; }); };
    p.toString = function () { return this.toArray().join(' '); };
    if (keys.length === 3) p.cross = function (o) { return new V(this.y * o.z - this.z * o.y, this.z * o.x - this.x * o.z, this.x * o.y - this.y * o.x); };
    if (keys.length === 2) p.perpendicular = function () { return new V(-this.y, this.x); };
    ['r', 'g', 'b', 'a'].slice(0, keys.length).forEach(function (n, i) { Object.defineProperty(p, n, { get: function () { return this[keys[i]]; }, set: function (v) { this[keys[i]] = v; } }); });
    return V;
  }
  var Vec2 = makeVec(['x', 'y']), Vec3 = makeVec(['x', 'y', 'z']), Vec4 = makeVec(['x', 'y', 'z', 'w']);

  // Matrices 4×4 rangées par colonnes.
  function mul4(a, b) { var r = new Float32Array(16); for (var c = 0; c < 4; c++) for (var l = 0; l < 4; l++) r[c * 4 + l] = a[l] * b[c * 4] + a[4 + l] * b[c * 4 + 1] + a[8 + l] * b[c * 4 + 2] + a[12 + l] * b[c * 4 + 3]; return r; }
  function identity() { return new Float32Array([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]); }
  function trs(p, a, s) { // a : angles en radians, rotation Z puis Y puis X
    var cx = Math.cos(a[0]), sx = Math.sin(a[0]), cy = Math.cos(a[1]), sy = Math.sin(a[1]), cz = Math.cos(a[2]), sz = Math.sin(a[2]);
    return new Float32Array([cz * cy * s[0], sz * cy * s[0], -sy * s[0], 0,
      (cz * sy * sx - sz * cx) * s[1], (sz * sy * sx + cz * cx) * s[1], cy * sx * s[1], 0,
      (cz * sy * cx + sz * sx) * s[2], (sz * sy * cx - cz * sx) * s[2], cy * cx * s[2], 0, p[0], p[1], p[2], 1]);
  }
  function inv4(m) {
    var r = new Float32Array(16), b = [];
    function d(i, j) { return m[i * 4] * 0 + 0; }
    var a00 = m[0], a01 = m[1], a02 = m[2], a03 = m[3], a10 = m[4], a11 = m[5], a12 = m[6], a13 = m[7], a20 = m[8], a21 = m[9], a22 = m[10], a23 = m[11], a30 = m[12], a31 = m[13], a32 = m[14], a33 = m[15];
    b[0] = a00 * a11 - a01 * a10; b[1] = a00 * a12 - a02 * a10; b[2] = a00 * a13 - a03 * a10; b[3] = a01 * a12 - a02 * a11; b[4] = a01 * a13 - a03 * a11; b[5] = a02 * a13 - a03 * a12;
    b[6] = a20 * a31 - a21 * a30; b[7] = a20 * a32 - a22 * a30; b[8] = a20 * a33 - a23 * a30; b[9] = a21 * a32 - a22 * a31; b[10] = a21 * a33 - a23 * a31; b[11] = a22 * a33 - a23 * a32;
    var det = b[0] * b[11] - b[1] * b[10] + b[2] * b[9] + b[3] * b[8] - b[4] * b[7] + b[5] * b[6];
    if (!det) return identity();
    det = 1 / det;
    r[0] = (a11 * b[11] - a12 * b[10] + a13 * b[9]) * det; r[1] = (a02 * b[10] - a01 * b[11] - a03 * b[9]) * det; r[2] = (a31 * b[5] - a32 * b[4] + a33 * b[3]) * det; r[3] = (a22 * b[4] - a21 * b[5] - a23 * b[3]) * det;
    r[4] = (a12 * b[8] - a10 * b[11] - a13 * b[7]) * det; r[5] = (a00 * b[11] - a02 * b[8] + a03 * b[7]) * det; r[6] = (a32 * b[2] - a30 * b[5] - a33 * b[1]) * det; r[7] = (a20 * b[5] - a22 * b[2] + a23 * b[1]) * det;
    r[8] = (a10 * b[10] - a11 * b[8] + a13 * b[6]) * det; r[9] = (a01 * b[8] - a00 * b[10] - a03 * b[6]) * det; r[10] = (a30 * b[4] - a31 * b[2] + a33 * b[0]) * det; r[11] = (a21 * b[2] - a20 * b[4] - a23 * b[0]) * det;
    r[12] = (a11 * b[7] - a10 * b[9] - a12 * b[6]) * det; r[13] = (a00 * b[9] - a01 * b[7] + a02 * b[6]) * det; r[14] = (a31 * b[1] - a30 * b[3] - a32 * b[0]) * det; r[15] = (a20 * b[3] - a21 * b[1] + a22 * b[0]) * det;
    return r;
  }

  // ================================================================== Paquet de la scène

  var files = {}, texts = new TextDecoder('utf-8');
  function readPackage(buffer) {
    var v = new DataView(buffer), o = 0, list = [];
    function str() { var n = v.getInt32(o, true); o += 4; if (n < 0 || n > 4096) throw new Error('paquet illisible'); var s = texts.decode(new Uint8Array(buffer, o, n)); o += n; return s; }
    if (str().indexOf('PKGV') !== 0) throw new Error('paquet illisible');
    var count = v.getInt32(o, true); o += 4;
    for (var i = 0; i < count; i++) { var n = str().replace(/\\/g, '/'); list.push([n, v.getInt32(o, true), v.getInt32(o + 4, true)]); o += 8; }
    list.forEach(function (e) { if (o + e[1] + e[2] <= buffer.byteLength) files[e[0].toLowerCase()] = new Uint8Array(buffer, o + e[1], e[2]); });
  }
  function file(name) { return files[String(name).replace(/\\/g, '/').toLowerCase()] || null; }
  function textFile(name) { var f = file(name); return f ? texts.decode(f).replace(/^﻿/, '') : null; }
  function jsonFile(name) { var t = textFile(name); if (t == null) return null; try { return JSON.parse(t); } catch (e) { try { return JSON.parse(t.replace(/,\s*([}\]])/g, '$1')); } catch (e2) { note('Fichier illisible : ' + name); return null; } } }

  // ================================================================== Carte graphique

  var canvas = document.getElementById('c');
  var gl = canvas.getContext('webgl2', { alpha: false, antialias: false, depth: false, stencil: false, preserveDrawingBuffer: true, powerPreference: 'high-performance' });
  if (!gl) { window.galetError = 'WebGL indisponible'; window.galetReady = true; return; }
  var s3tc = gl.getExtension('WEBGL_compressed_texture_s3tc'), aniso = gl.getExtension('EXT_texture_filter_anisotropic');
  var MAX = gl.getParameter(gl.MAX_TEXTURE_SIZE);
  canvas.addEventListener('webglcontextlost', function () { setTimeout(function () { location.reload(); }, 1500); });
  gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
  gl.pixelStorei(gl.UNPACK_COLORSPACE_CONVERSION_WEBGL, gl.NONE);

  function compile(type, src) {
    var s = gl.createShader(type);
    gl.shaderSource(s, src); gl.compileShader(s);
    return s;
  }
  function link(vert, frag) {
    var p = gl.createProgram(), v = compile(gl.VERTEX_SHADER, vert), f = compile(gl.FRAGMENT_SHADER, frag);
    gl.attachShader(p, v); gl.attachShader(p, f);
    gl.bindAttribLocation(p, 0, 'a_Position'); gl.bindAttribLocation(p, 1, 'a_TexCoord');
    gl.linkProgram(p);
    if (!gl.getProgramParameter(p, gl.LINK_STATUS)) {
      var log = (gl.getShaderInfoLog(v) || '') + (gl.getShaderInfoLog(f) || '') + (gl.getProgramInfoLog(p) || '');
      var at = /0:(\d+)/.exec(log), bad = gl.getShaderInfoLog(v) ? vert : frag;
      throw new Error(log.slice(0, 260) + (at ? ' → ' + bad.split('\n')[at[1] - 1] : ''));
    }
    gl.deleteShader(v); gl.deleteShader(f);
    var active = {}, n = gl.getProgramParameter(p, gl.ACTIVE_UNIFORMS);
    for (var i = 0; i < n; i++) { var u = gl.getActiveUniform(p, i), name = u.name.replace(/\[0\]$/, ''); active[name] = { loc: gl.getUniformLocation(p, u.name), type: u.type, size: u.size }; }
    return { p: p, u: active };
  }

  function quad(w, h) { // coin haut gauche : texture (0,0)
    var x = w / 2, y = h / 2;
    return mesh(new Float32Array([-x, y, 0, 0, 0, x, y, 0, 1, 0, -x, -y, 0, 0, 1, x, -y, 0, 1, 1]), null);
  }
  function mesh(data, index) {
    var m = { vao: gl.createVertexArray(), vbo: gl.createBuffer(), count: index ? index.length : 4, indexed: !!index };
    gl.bindVertexArray(m.vao);
    gl.bindBuffer(gl.ARRAY_BUFFER, m.vbo); gl.bufferData(gl.ARRAY_BUFFER, data, index ? gl.DYNAMIC_DRAW : gl.STATIC_DRAW);
    gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, 3, gl.FLOAT, false, 20, 0);
    gl.enableVertexAttribArray(1); gl.vertexAttribPointer(1, 2, gl.FLOAT, false, 20, 12);
    if (index) { gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, gl.createBuffer()); gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, index, gl.STATIC_DRAW); }
    gl.bindVertexArray(null);
    return m;
  }
  function drawMesh(m) {
    gl.bindVertexArray(m.vao);
    if (m.indexed) gl.drawElements(gl.TRIANGLES, m.count, gl.UNSIGNED_SHORT, 0); else gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
  }
  // Plein cadre pour les étapes qui ne passent pas par une matrice : haut de l'image en y = -1.
  var full = mesh(new Float32Array([-1, -1, 0, 0, 0, 1, -1, 0, 1, 0, -1, 1, 0, 0, 1, 1, 1, 0, 1, 1]), null);

  function params(t, clamp, nearest, mips) {
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, clamp ? gl.CLAMP_TO_EDGE : gl.REPEAT);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, clamp ? gl.CLAMP_TO_EDGE : gl.REPEAT);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, nearest ? gl.NEAREST : gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, nearest ? gl.NEAREST : mips ? gl.LINEAR_MIPMAP_LINEAR : gl.LINEAR);
    if (mips && aniso) gl.texParameterf(gl.TEXTURE_2D, aniso.TEXTURE_MAX_ANISOTROPY_EXT, 4);
  }

  function target(w, h) {
    w = Math.max(1, Math.min(MAX, Math.round(w))); h = Math.max(1, Math.min(MAX, Math.round(h)));
    var t = { tex: gl.createTexture(), fb: gl.createFramebuffer(), pw: w, ph: h, w: w, h: h, iw: w, ih: h };
    gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, t.tex);
    gl.texStorage2D(gl.TEXTURE_2D, 1, gl.RGBA8, w, h); params(t, true, false, false);
    gl.bindFramebuffer(gl.FRAMEBUFFER, t.fb);
    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, t.tex, 0);
    gl.clearColor(0, 0, 0, 0); gl.clear(gl.COLOR_BUFFER_BIT);
    return t;
  }
  function free(t) { if (t) { gl.deleteTexture(t.tex); if (t.fb) gl.deleteFramebuffer(t.fb); } }

  // ------------------------------------------------------------------ Textures .tex

  function lz4(src, size) {
    var out = new Uint8Array(size), i = 0, o = 0, n = src.length;
    while (i < n) {
      var token = src[i++], len = token >> 4, b;
      if (len === 15) do { b = src[i++]; len += b; } while (b === 255);
      out.set(src.subarray(i, i + len), o); i += len; o += len;
      if (i >= n) break;
      var back = src[i] | src[i + 1] << 8; i += 2;
      var m = token & 15;
      if (m === 15) do { b = src[i++]; m += b; } while (b === 255);
      m += 4;
      var from = o - back;
      if (from < 0) throw new Error('texture abîmée');
      if (back >= m) { out.copyWithin(o, from, from + m); o += m; } else while (m-- > 0) out[o++] = out[from++];
    }
    return out;
  }

  var textures = {};
  async function loadTexture(name) {
    var raw = file('materials/' + name + '.tex');
    if (!raw) return null;
    var v = new DataView(raw.buffer, raw.byteOffset, raw.byteLength), o = 0;
    function tag() { var s = ''; while (raw[o]) s += String.fromCharCode(raw[o++]); o++; return s; }
    function i32() { var r = v.getInt32(o, true); o += 4; return r; }
    function f32() { var r = v.getFloat32(o, true); o += 4; return r; }
    if (tag() !== 'TEXV0005') throw new Error('format inconnu');
    tag();
    var format = i32(), flags = i32(), tw = i32(), th = i32(), iw = i32(), ih = i32(); i32();
    var version = parseInt(tag().slice(4), 10), images = i32(), embedded = version >= 3 ? i32() : -1, video = false;
    if (version >= 4) { video = i32() === 1; if (!(embedded === -1 && video)) { video = video && embedded === 35; } }
    var t = { w: tw, h: th, iw: iw || tw, ih: ih || th, format: format, pages: [], frames: null };
    var clamp = !!(flags & 2), nearest = !!(flags & 1);
    for (var p = 0; p < images; p++) {
      var mips = i32(), tex = gl.createTexture(), levels = [];
      for (var m = 0; m < mips; m++) {
        if (version >= 4 && video) { i32(); i32(); tag(); i32(); }
        var w = i32(), h = i32(), packed = 0, plain = 0;
        if (version >= 2) { packed = i32(); plain = i32(); }
        var size = i32(), data = raw.subarray(o, o + size); o += size;
        levels.push({ w: w, h: h, packed: packed === 1, plain: plain, data: data });
      }
      if (!levels.length) throw new Error('texture vide');
      var first = levels[0], isFile = false, d0 = first.packed ? lz4(first.data, first.plain) : first.data;
      var sig = String.fromCharCode(d0[4], d0[5], d0[6], d0[7]);
      if (video || sig === 'ftyp') { await movie(t, d0, tex); t.pages.push(tex); continue; }
      var bitmap = null;
      if (embedded >= 0) { bitmap = await createImageBitmap(new Blob([d0]), { premultiplyAlpha: 'none', colorSpaceConversion: 'none' }); isFile = true; }
      gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, tex);
      var mip = false;
      if (isFile) {
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, bitmap);
        // L'image jointe n'est pas toujours complétée jusqu'à la taille de la texture.
        if (bitmap.width !== tw || bitmap.height !== th) { t.w = bitmap.width; t.h = bitmap.height; t.iw = Math.min(t.iw, t.w); t.ih = Math.min(t.ih, t.h); }
        mip = bitmap.width > 256 && !nearest; bitmap.close();
        if (mip) gl.generateMipmap(gl.TEXTURE_2D);
      } else if (format === 4 || format === 6 || format === 7) {
        if (!s3tc) throw new Error('texture compressée non lue par cette carte');
        var cf = format === 4 ? s3tc.COMPRESSED_RGBA_S3TC_DXT5_EXT : format === 6 ? s3tc.COMPRESSED_RGBA_S3TC_DXT3_EXT : s3tc.COMPRESSED_RGBA_S3TC_DXT1_EXT;
        levels.forEach(function (l, i) { gl.compressedTexImage2D(gl.TEXTURE_2D, i, cf, l.w, l.h, 0, i === 0 ? d0 : l.packed ? lz4(l.data, l.plain) : l.data); });
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAX_LEVEL, levels.length - 1);
        mip = levels.length > 1;
      } else {
        var f = format === 0 ? [gl.RGBA8, gl.RGBA, 4] : format === 8 ? [gl.RG8, gl.RG, 2] : format === 9 ? [gl.R8, gl.RED, 1] : null;
        if (!f) throw new Error('format de texture ' + format + ' non lu');
        gl.texImage2D(gl.TEXTURE_2D, 0, f[0], first.w, first.h, 0, f[1], gl.UNSIGNED_BYTE, d0.subarray(0, first.w * first.h * f[2]));
        mip = format === 0 && first.w > 256 && !nearest;
        if (mip) gl.generateMipmap(gl.TEXTURE_2D);
      }
      params(t, clamp, nearest, mip);
      t.pages.push(tex);
    }
    t.tex = t.pages[0];
    // Planche d'images animées (GIF, sprites) : la suite du fichier décrit chaque case.
    if (o + 12 < raw.length && String.fromCharCode(raw[o], raw[o + 1], raw[o + 2], raw[o + 3]) === 'TEXS') {
      var sv = parseInt(tag().slice(4), 10), n = i32(), fw = 0, fh = 0;
      if (sv >= 3) { fw = i32(); fh = i32(); }
      t.frames = []; t.duration = 0;
      for (var k = 0; k < n && o + 32 <= raw.length; k++) {
        var page = i32(), time = f32(), r = sv === 1 ? [i32(), i32(), i32(), i32(), i32(), i32()] : [f32(), f32(), f32(), f32(), f32(), f32()];
        var fwid = r[2] || r[3], fhei = r[5] || r[4];
        t.frames.push({ page: page, time: time > 0 ? time : 0.04, at: t.duration, x: r[0] / tw, y: r[1] / th, ax: r[2] / tw, ay: r[3] / th, bx: r[4] / tw, by: r[5] / th, w: Math.abs(fwid), h: Math.abs(fhei) });
        t.duration += time > 0 ? time : 0.04;
      }
      if (!t.frames.length) t.frames = null;
      else { t.iw = fw || t.frames[0].w; t.ih = fh || t.frames[0].h; }
    }
    return t;
  }

  async function movie(t, data, tex) {
    var el = document.createElement('video');
    el.muted = true; el.loop = true; el.playsInline = true; el.src = URL.createObjectURL(new Blob([data], { type: 'video/mp4' }));
    await new Promise(function (ok) { el.onloadeddata = ok; el.onerror = function () { note('Vidéo de scène illisible'); ok(); }; setTimeout(ok, 8000); });
    el.play().catch(function () { });
    gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, tex);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([0, 0, 0, 255]));
    params(t, true, false, false);
    t.video = el; t.tex = tex;
    if (el.videoWidth) { t.w = t.iw = el.videoWidth; t.h = t.ih = el.videoHeight; }
  }

  function fromPixels(w, h, px, clamp, mips) {
    var t = { tex: gl.createTexture(), w: w, h: h, iw: w, ih: h, format: 0 };
    gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, t.tex);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, w, h, 0, gl.RGBA, gl.UNSIGNED_BYTE, px);
    if (mips) gl.generateMipmap(gl.TEXTURE_2D);
    params(t, clamp, false, mips);
    return t;
  }

  // ------------------------------------------------------------------ Textures fournies d'origine par l'éditeur : recréées ici

  function random(seed) { return function () { seed = seed + 0x6D2B79F5 | 0; var t = Math.imul(seed ^ seed >>> 15, 1 | seed); t = t + Math.imul(t ^ t >>> 7, 61 | t) ^ t; return ((t ^ t >>> 14) >>> 0) / 4294967296; }; }
  function clouds(n, seed, base, octaves) { // bruit doux qui se répète sans couture
    var rnd = random(seed), out = new Float32Array(n * n), total = 0, weight = 1;
    for (var o = 0; o < octaves; o++, weight /= 2) {
      var f = base << o; if (f > n / 2) break;
      var g = new Float32Array(f * f).map(rnd); total += weight;
      for (var y = 0; y < n; y++) for (var x = 0; x < n; x++) {
        var fx = x / n * f, fy = y / n * f, x0 = fx | 0, y0 = fy | 0, ax = fx - x0, ay = fy - y0, x1 = (x0 + 1) % f, y1 = (y0 + 1) % f;
        ax = ax * ax * (3 - 2 * ax); ay = ay * ay * (3 - 2 * ay);
        out[y * n + x] += weight * ((g[y0 * f + x0] * (1 - ax) + g[y0 * f + x1] * ax) * (1 - ay) + (g[y1 * f + x0] * (1 - ax) + g[y1 * f + x1] * ax) * ay);
      }
    }
    for (var i = 0; i < out.length; i++) out[i] = Math.max(0, Math.min(1, 0.5 + (out[i] / total - 0.5) * 1.8));
    return out;
  }
  function paint(n, f, clamp, mips) {
    var px = new Uint8Array(n * n * 4);
    for (var y = 0; y < n; y++) for (var x = 0; x < n; x++) { var c = f(x, y, (x + 0.5) / n * 2 - 1, (y + 0.5) / n * 2 - 1), i = (y * n + x) * 4; for (var k = 0; k < 4; k++) px[i + k] = Math.max(0, Math.min(255, Math.round(c[k] * 255))); }
    return fromPixels(n, n, px, clamp, mips);
  }
  function smooth(a, b, x) { x = Math.max(0, Math.min(1, (x - a) / (b - a))); return x * x * (3 - 2 * x); }
  function builtin(name) {
    var n = name.toLowerCase(), c, r = random(99);
    if (n.indexOf('util/white') === 0) return fromPixels(1, 1, new Uint8Array([255, 255, 255, 255]), false);
    if (n.indexOf('util/black') === 0) return fromPixels(1, 1, new Uint8Array([0, 0, 0, 255]), false);
    if (n.indexOf('util/noflow') === 0) return fromPixels(1, 1, new Uint8Array([127, 127, 0, 255]), false);
    if (n.indexOf('normal') >= 0) { c = clouds(256, 5, 8, 4); return paint(256, function (x, y) { var dx = c[y * 256 + (x + 1) % 256] - c[y * 256 + (x + 255) % 256], dy = c[(y + 1) % 256 * 256 + x] - c[(y + 255) % 256 * 256 + x]; return [0.5 + dx * 3, 0.5 + dy * 3, 1, 1]; }, false, true); }
    if (n.indexOf('cloud') >= 0 || n.indexOf('perlin') >= 0) { c = clouds(256, 7, 4, 6); return paint(256, function (x, y) { var v = c[y * 256 + x]; return [v, v, v, 1]; }, false, true); }
    if (n.indexOf('noise') >= 0) { var a = clouds(256, 1, 32, 3), b = clouds(256, 2, 32, 3), d = clouds(256, 3, 32, 3); return paint(256, function (x, y) { var i = y * 256 + x; return [a[i], b[i], d[i], 1]; }, false, true); }
    if (n.indexOf('gradient/') === 0) {
      var px = new Uint8Array(256 * 4);
      for (var i = 0; i < 256; i++) { var t = i / 255, col = n.indexOf('fire') >= 0 ? [1, 1 - t * 0.9, Math.max(0, 0.7 - t * 1.6)] : n.indexOf('iridescent') >= 0 || n.indexOf('rainbow') >= 0 ? [0.5 + 0.5 * Math.cos(6.28 * t), 0.5 + 0.5 * Math.cos(6.28 * (t - 0.33)), 0.5 + 0.5 * Math.cos(6.28 * (t - 0.66))] : [1 - t, 1 - t, 1 - t]; px.set([col[0] * 255, col[1] * 255, col[2] * 255, 255], i * 4); }
      return fromPixels(256, 1, px, true);
    }
    if (n.indexOf('particle/') >= 0) {
      if (/fog|smoke|cloud|mist|steam/.test(n)) { c = clouds(256, 11 + n.length, 4, 5); return paint(256, function (x, y, u, v) { var q = Math.sqrt(u * u + v * v), k = smooth(1, 0.15, q) * smooth(0.25, 0.85, c[y * 256 + x]); return [1, 1, 1, k * 0.35]; }, true, true); }
      if (/flare|ray|star|glint|spark/.test(n)) return paint(128, function (x, y, u, v) { var q = Math.sqrt(u * u + v * v), k = Math.pow(Math.max(0, 1 - q), 3) + 0.6 * Math.pow(Math.max(0, 1 - Math.abs(u)), 2) * Math.exp(-Math.abs(v) * 40) + 0.6 * Math.pow(Math.max(0, 1 - Math.abs(v)), 2) * Math.exp(-Math.abs(u) * 40); return [1, 1, 1, Math.min(1, k) * smooth(1, 0.8, q)]; }, true, true);
      if (/drop|rain|streak|trail/.test(n)) return paint(64, function (x, y, u, v) { return [1, 1, 1, Math.pow(Math.max(0, 1 - Math.abs(u)), 1.5) * smooth(1, 0.5, Math.abs(v))]; }, true, true);
      if (/ring|circle|bubble/.test(n)) return paint(128, function (x, y, u, v) { var q = Math.sqrt(u * u + v * v); return [1, 1, 1, Math.exp(-Math.pow((q - 0.8) * 14, 2))]; }, true, true);
      if (/halo_?[4-9]|glow/.test(n)) return paint(128, function (x, y, u, v) { var q = Math.sqrt(u * u + v * v); return [1, 1, 1, Math.pow(Math.max(0, 1 - q), 2.6)]; }, true, true);
      return paint(128, function (x, y, u, v) { var q = Math.sqrt(u * u + v * v); return [1, 1, 1, Math.pow(smooth(1, 0, q), 1.6)]; }, true, true);
    }
    return null;
  }

  function texture(name) {
    if (!name) return null;
    var key = name.toLowerCase();
    if (!(key in textures)) { textures[key] = builtin(name); if (!textures[key] && key[0] !== '_' && key[0] !== '$') note('Texture absente : ' + name); }
    return textures[key];
  }

  // ================================================================== Réglages, animations et scripts

  var scene, general, user = {}, W = 1920, H = 1080, layers = [], byId = {}, byName = {}, scripted = [], clock = { t: 0, dt: 0, frame: 0 };
  var dirty = true, moving = false, mouse = { x: 0.5, y: 0.5, sx: 0.5, sy: 0.5, lx: 0.5, ly: 0.5, down: false, seen: false };
  function touch() { dirty = true; }

  function parse(v) {
    if (typeof v !== 'string') return v;
    if (/^\s*-?[\d.]+(e[+-]?\d+)?(\s+-?[\d.]+(e[+-]?\d+)?)+\s*$/i.test(v)) { var a = v.trim().split(/\s+/); return a.length === 2 ? new Vec2(v) : a.length === 3 ? new Vec3(v) : new Vec4(v); }
    return v;
  }
  function userValue(raw) { // { user: "nom" | { name, condition }, value }
    var u = raw.user, name = typeof u === 'string' ? u : u && u.name;
    if (name !== undefined && name !== null && user[name] !== undefined) {
      if (typeof u === 'object' && u.condition !== undefined) return String(user[name]).toLowerCase() === String(u.condition).toLowerCase();
      return user[name];
    }
    return raw.value;
  }

  function Track(def, base) { // courbe d'animation de l'éditeur
    this.c = []; var o = def.options || {};
    for (var i = 0; i < 4 && def['c' + i]; i++) this.c.push(def['c' + i].slice().sort(function (a, b) { return a.frame - b.frame; }));
    this.fps = num(o.fps, 30) || 30; this.frameCount = num(o.length, 1) || 1; this.mode = o.mode || 'loop'; this.relative = !!def.relative; this.base = base; this.rate = 1;
    this.time = 0; this.playing = !o.startpaused; this.name = o.name || '';
  }
  Track.prototype = {
    play: function () { if (this.mode === 'single' && this.time * this.fps >= this.frameCount) this.time = 0; this.playing = true; },
    pause: function () { this.playing = false; }, stop: function () { this.playing = false; this.time = 0; touch(); }, isPlaying: function () { return this.playing; },
    getFrame: function () { return this.frame(); }, setFrame: function (f) { this.time = f / this.fps; touch(); },
    frame: function () {
      var f = this.time * this.fps, n = this.frameCount;
      if (this.mode === 'single') return Math.max(0, Math.min(f, n));
      if (this.mode === 'mirror') { f = (f % (2 * n) + 2 * n) % (2 * n); return f > n ? 2 * n - f : f; }
      return (f % n + n) % n;
    },
    step: function (dt) { if (this.playing) { this.time += dt * this.rate; if (this.mode === 'single' && this.time * this.fps >= this.frameCount) this.playing = false; touch(); } },
    value: function () {
      var f = this.frame(), self = this, v = this.c.map(function (k) { return self.channel(k, f); });
      var b = this.relative && this.base !== undefined ? (typeof this.base === 'object' ? this.base.toArray() : [num(this.base)]) : null;
      if (b) v = v.map(function (x, i) { return x + (b[i] || 0); });
      return v.length === 1 ? v[0] : v.length === 2 ? new Vec2(v) : v.length === 3 ? new Vec3(v) : new Vec4(v);
    },
    channel: function (k, f) {
      if (!k.length) return 0;
      if (f <= k[0].frame) return num(k[0].value);
      for (var i = 1; i < k.length; i++) if (f <= k[i].frame) {
        var a = k[i - 1], b = k[i], d = b.frame - a.frame || 1, t = (f - a.frame) / d;
        var fa = a.front && a.front.enabled ? a.front : null, bb = b.back && b.back.enabled ? b.back : null;
        if (!fa && !bb) return a.value + (b.value - a.value) * t;
        var x1 = fa ? Math.max(0, Math.min(1, num(fa.x) / d)) : 0, y1 = a.value + (fa ? num(fa.y) : 0), x2 = bb ? Math.max(0, Math.min(1, 1 + num(bb.x) / d)) : 1, y2 = b.value + (bb ? num(bb.y) : 0);
        var lo = 0, hi = 1, s = t;
        for (var n = 0; n < 18; n++) { s = (lo + hi) / 2; var x = 3 * (1 - s) * (1 - s) * s * x1 + 3 * (1 - s) * s * s * x2 + s * s * s; if (x < t) lo = s; else hi = s; }
        return (1 - s) * (1 - s) * (1 - s) * a.value + 3 * (1 - s) * (1 - s) * s * y1 + 3 * (1 - s) * s * s * y2 + s * s * s * b.value;
      }
      return num(k[k.length - 1].value);
    }
  };
  var tracks = [];

  /** Valeur d'un réglage : fixe, liée à une option de l'auteur, animée par une courbe ou calculée par un script. */
  function Prop(raw, def, owner, label) {
    this.value = def; this.track = null;
    if (raw === undefined || raw === null) return;
    if (typeof raw === 'object' && !Array.isArray(raw)) {
      var v = parse(userValue(raw)); if (v !== undefined && v !== null) this.value = this.cast(v, def);
      if (raw.animation) { this.track = new Track(raw.animation, this.value); tracks.push(this); }
      if (typeof raw.script === 'string') scripted.push({ prop: this, owner: owner, source: raw.script, props: raw.scriptproperties || {}, label: label });
    } else this.value = this.cast(parse(raw), def);
  }
  Prop.prototype.cast = function (v, def) {
    if (def instanceof Vec3 && !(v instanceof Vec3)) return typeof v === 'object' && v ? new Vec3(v.x, v.y, v.z) : new Vec3(num(v));
    if (def instanceof Vec2 && !(v instanceof Vec2)) return typeof v === 'object' && v ? new Vec2(v.x, v.y) : new Vec2(num(v));
    if (typeof def === 'number' && typeof v !== 'number') return typeof v === 'object' && v ? num(v.x, def) : num(v, def);
    if (typeof def === 'boolean' && typeof v !== 'boolean') return v === 'false' ? false : !!v;
    if (typeof def === 'string' && typeof v !== 'string') return String(v);
    return v;
  };
  Prop.prototype.set = function (v) {
    if (v === undefined || v === null) return;
    v = this.cast(v, this.value);
    if (typeof v === 'number' && !isFinite(v)) return;
    var same = typeof v === 'object' && v && v.equals ? v.equals(this.value) : v === this.value;
    if (!same) { this.value = v && v.copy ? v.copy() : v; touch(); }
  };

  var WEMath = {
    smoothStep: function (a, b, x) { return smooth(a, b, x); }, mix: function (a, b, t) { return a && a.mix ? a.mix(b, t) : a + (b - a) * t; }, lerp: function (a, b, t) { return a + (b - a) * t; },
    clamp: function (x, a, b) { return Math.max(a, Math.min(b, x)); }, deg2rad: Math.PI / 180, rad2deg: 180 / Math.PI, step: function (e, x) { return x < e ? 0 : 1; }
  };
  var WEColor = {
    rgb2hsv: function (c) { var mx = Math.max(c.x, c.y, c.z), mn = Math.min(c.x, c.y, c.z), d = mx - mn, h = !d ? 0 : mx === c.x ? ((c.y - c.z) / d + 6) % 6 : mx === c.y ? (c.z - c.x) / d + 2 : (c.x - c.y) / d + 4; return new Vec3(h / 6, mx ? d / mx : 0, mx); },
    hsv2rgb: function (c) { function f(n) { var k = (n + c.x * 6) % 6; return c.z - c.z * c.y * Math.max(0, Math.min(k, 4 - k, 1)); } return new Vec3(f(5), f(3), f(1)); },
    normalizeColor: function (c) { return new Vec3(c).divide(255); }, expandColor: function (c) { return new Vec3(c).multiply(255); }
  };
  var WEVector = { angleVector2: function (a) { a *= Math.PI / 180; return new Vec2(Math.cos(a), Math.sin(a)); }, vectorAngle2: function (v) { return Math.atan2(v.y, v.x) * 180 / Math.PI; } };
  var MediaPlaybackEvent = { PLAYBACK_STOPPED: 0, PLAYBACK_PLAYING: 1, PLAYBACK_PAUSED: 2 };
  var silence = {};
  function audio(n) { n = n || 64; return silence[n] || (silence[n] = { left: new Array(n).fill(0), right: new Array(n).fill(0), average: new Array(n).fill(0), resolution: n }); }
  var engine = {
    frametime: 0, runtime: 0, timeOfDay: 0, userProperties: {}, AUDIO_RESOLUTION_16: 16, AUDIO_RESOLUTION_32: 32, AUDIO_RESOLUTION_64: 64,
    isDesktopDevice: function () { return true; }, isMobileDevice: function () { return false; }, isTabletDevice: function () { return false; }, isWallpaper: function () { return true; }, isScreensaver: function () { return false; },
    isRunningInEditor: function () { return false; }, isPortrait: function () { return H > W; }, isLandscape: function () { return W >= H; },
    registerAudioBuffers: audio, registerAsset: function (f) { return { file: f, name: f, toString: function () { return f; } }; }, openUserShortcut: function () { },
    setTimeout: function (f, d) { var id = window.setTimeout(guarded(f), d || 0); return function () { clearTimeout(id); }; },
    setInterval: function (f, d) { var id = window.setInterval(guarded(f), Math.max(10, d || 0)); return function () { clearInterval(id); }; }
  };
  function guarded(f) { return function () { try { f(); } catch (e) { note('Script : ' + e.message); } touch(); }; }
  var shared = {}, memory = {};
  var storage = {
    LOCATION_GLOBAL: 'global', LOCATION_SCREEN: 'screen',
    get: function (k) { try { var v = window.localStorage.getItem('scene:' + k); if (v == null) return memory[k]; v = JSON.parse(v); return v && v.__v ? (v.__v === 3 ? new Vec3(v.a) : new Vec2(v.a)) : v; } catch (e) { return memory[k]; } },
    set: function (k, v) { memory[k] = v; try { window.localStorage.setItem('scene:' + k, JSON.stringify(v && v.toArray ? { __v: v.toArray().length, a: v.toArray() } : v)); } catch (e) { } },
    delete: function (k) { delete memory[k]; try { window.localStorage.removeItem('scene:' + k); } catch (e) { } },
    clear: function () { memory = {}; try { window.localStorage.clear(); } catch (e) { } }
  };
  storage.remove = storage.delete;
  var input = {}; // position de la souris dans la scène
  Object.defineProperties(input, {
    cursorWorldPosition: { get: function () { var p = worldMouse(); return new Vec3(p[0], p[1], 0); } },
    cursorScreenPosition: { get: function () { return new Vec2(mouse.x * canvas.width, mouse.y * canvas.height); } },
    cursorLeftDown: { get: function () { return mouse.down; } }
  });

  var EVENTS = ['init', 'update', 'destroy', 'applyUserProperties', 'applyGeneralSettings', 'resizeScreen', 'cursorEnter', 'cursorLeave', 'cursorMove', 'cursorDown', 'cursorUp', 'cursorClick',
    'mediaStatusChanged', 'mediaPlaybackChanged', 'mediaPropertiesChanged', 'mediaThumbnailChanged', 'mediaTimelineChanged', 'animationEvent'];
  function scriptProperties(given) {
    return function () {
      var o = {}, add = function (d) { if (d && d.name !== undefined) { var v = d.value; if (v === undefined && d.options && d.options.length) v = d.options[0].value; o[d.name] = parse(v); } return px; };
      var px = new Proxy({}, { get: function (t, k) { return k === 'finish' ? function () { for (var g in given) { var r = given[g]; if (r && typeof r === 'object' && !Array.isArray(r)) r = userValue(r); if (r !== undefined && r !== null) o[g] = parse(r); } return o; } : add; } });
      return px;
    };
  }
  function startScript(s) {
    var names = [], body = s.source.replace(/^﻿/, '').replace(/^[ \t]*import\s+([\s\S]*?)\s+from\s+['"](\w+)['"];?/gm, function (m, what, mod) {
      what = what.replace(/^\*\s+as\s+/, '').trim();
      return what === mod ? '' : what[0] === '{' ? 'const ' + what.replace(/\s+as\s+/g, ': ') + ' = ' + mod + ';' : 'const ' + what + ' = ' + mod + ';';
    }).replace(/^([ \t]*)export\s+default\s+/gm, '$1').replace(/(^|[;\n}])([ \t]*)export\s+(?=(async\s+)?(function|var|let|const|class)\b)/g, '$1$2').replace(/^[ \t]*export\s*\{[^}]*\};?/gm, '');
    var args = ['createScriptProperties', 'engine', 'thisScene', 'thisLayer', 'thisObject', 'shared', 'console', 'input', 'localStorage', 'Vec2', 'Vec3', 'Vec4', 'WEMath', 'WEColor', 'WEVector', 'MediaPlaybackEvent', 'window', 'document', 'fetch', 'XMLHttpRequest', 'globalThis', 'self'];
    var tail = '\n;return {' + EVENTS.map(function (n) { return n + ': typeof ' + n + " === 'function' ? " + n + ' : null'; }).join(', ') + '};';
    var quiet = { log: function () { }, error: function () { }, warn: function () { }, info: function () { } };
    var layer = s.owner && s.owner.api ? s.owner.api : s.owner && s.owner.layer ? s.owner.layer.api : null;
    var thing = s.owner && s.owner.thing || layer;
    if (s.prop.track && thing === layer) thing = Object.create(layer, { getAnimation: { value: function () { return s.prop.track; } } });
    try {
      s.run = new Function(args.join(','), body + tail)(scriptProperties(s.props), engine, sceneApi, layer, thing, shared, quiet, input, storage, Vec2, Vec3, Vec4, WEMath, WEColor, WEVector, MediaPlaybackEvent);
      s.timed = /update/.test(s.source) && s.label !== 'text';
    } catch (e) { s.run = {}; note('Script « ' + (s.owner && s.owner.name || '') + '.' + s.label + ' » : ' + e.message); }
    s.errors = 0;
  }
  function fire(s, name, arg) {
    if (!s.run || !s.run[name] || s.errors > 20) return undefined;
    try { return s.run[name](arg); } catch (e) { s.errors++; note('Script « ' + (s.owner && s.owner.name || '') + '.' + s.label + ' » : ' + e.message); return undefined; }
  }
  var DEG = Math.PI / 180;
  function give(s) { var v = s.prop.value; v = v && v.copy ? v.copy() : v; return s.label === 'angles' ? v.divide(DEG) : v; }
  function take(s, v) { if (v === undefined || v === null) return; if (s.label === 'angles' && typeof v === 'object') v = new Vec3(v).multiply(DEG); s.prop.set(v); }
  function broadcast(name, arg) { scripted.forEach(function (s) { fire(s, name, arg); }); touch(); }

  // ------------------------------------------------------------------ Ce que les scripts voient d'un élément

  function layerApi(l) {
    var api = {};
    function link(name, prop, deg) {
      Object.defineProperty(api, name, { enumerable: true, get: function () { var v = prop.value; return deg ? v.divide(DEG) : v && v.copy ? v.copy() : v; }, set: function (v) { if (v === undefined || v === null) return; prop.track = null; prop.set(deg ? new Vec3(v).multiply(DEG) : v); } });
    }
    api.name = l.name; api.id = l.id;
    ['origin', 'scale', 'visible', 'alpha', 'color', 'brightness', 'text', 'pointsize', 'parallaxDepth'].forEach(function (n) { if (l.p[n]) link(n, l.p[n]); });
    link('angles', l.p.angles, true);
    Object.defineProperty(api, 'size', { get: function () { return new Vec2(l.w, l.h); } });
    var still = { rate: 1, frameCount: 1, play: function () { }, pause: function () { }, stop: function () { }, getFrame: function () { return 0; }, setFrame: function () { }, isPlaying: function () { return false; } };
    api.getTextureAnimation = function () { return l.sprite || still; };
    api.getAnimation = function (n) { for (var k in l.p) if (l.p[k].track && (!n || l.p[k].track.name === n || k === n)) return l.p[k].track; return still; };
    api.getAnimationLayer = function (i) { return l.puppet && (l.puppet.layers[i] || l.puppet.layers.filter(function (a) { return a.name === i; })[0]) || still; };
    api.getAnimationLayerCount = function () { return l.puppet ? l.puppet.layers.length : 0; };
    api.getParent = function () { return l.parent ? l.parent.api : null; };
    api.setParent = function (p) { l.parent = p ? layers.filter(function (x) { return x.api === p; })[0] || null : null; touch(); };
    api.getChildren = function () { return layers.filter(function (x) { return x.parent === l; }).map(function (x) { return x.api; }); };
    api.getEffect = function (n) { var e = typeof n === 'number' ? l.effects[n] : l.effects.filter(function (x) { return x.name === n; })[0]; return e ? e.thing : null; };
    api.getEffectCount = function () { return l.effects.length; };
    api.getTransformMatrix = function () { return { m: Array.from(l.world || identity()) }; };
    ['play', 'stop', 'pause', 'emitParticles', 'rotateObjectSpace', 'setVideoTexture'].forEach(function (n) { api[n] = function () { }; });
    api.isPlaying = function () { return false; };
    api.getVideoTexture = function () { return still; };
    return api;
  }
  var sceneApi = {
    getLayer: function (n) { var l = typeof n === 'number' ? layers[n] : byName[n]; return l ? l.api : null; },
    getLayerByID: function (n) { return byId[n] ? byId[n].api : null; }, getLayerCount: function () { return layers.length; },
    getLayerIndex: function (a) { return layers.findIndex(function (l) { return l.api === a || l.name === a; }); },
    enumerateLayers: function () { return layers.map(function (l) { return l.api; }); },
    getInitialLayerConfig: function (a) { var l = layers.filter(function (x) { return x.api === a || x.name === a; })[0]; return l ? JSON.parse(JSON.stringify(l.def)) : {}; },
    createLayer: function (def) {
      if (typeof def === 'string' || def && def.file) def = { image: def.file || def };
      def = JSON.parse(JSON.stringify(def || {})); def.id = 'script' + layers.length;
      for (var k in def) if (def[k] && typeof def[k] === 'object' && def[k].script) def[k] = def[k].value;
      var l = build(def);
      if (!l) return {};
      var after = layers.filter(function (x) { return x.name === l.name; }).pop(); layers.splice(after ? layers.indexOf(after) + 1 : layers.length, 0, l);
      touch(); return l.api;
    },
    destroyLayer: function (a) { var i = layers.findIndex(function (l) { return l.api === a || l.name === a; }); if (i >= 0) { layers.splice(i, 1); touch(); return true; } return false; },
    sortLayer: function (a, i) { var at = layers.findIndex(function (l) { return l.api === a; }); if (at >= 0) layers.splice(i, 0, layers.splice(at, 1)[0]); touch(); },
    on: function () { }, off: function () { }, getAnimation: function () { return null; }
  };

  // ================================================================== Effets

  var programs = {};
  var BUILTINS = /^g_(Time|ModelViewProjectionMatrix|ModelViewProjectionMatrixInverse|ModelMatrix|ModelMatrixInverse|ViewProjectionMatrix|EffectTextureProjectionMatrix|EffectTextureProjectionMatrixInverse|EffectModelViewProjectionMatrix|EffectModelViewProjectionMatrixInverse|LayerModelMatrix|Texture\dResolution|Texture\dTexel|TexelSize|TexelSizeHalf|Screen|ParallaxPosition|PointerPosition|PointerPositionLast|PointerState|Daytime|DayTime|Frametime|Brightness|UserAlpha|Alpha|Color|Color4|EyePosition|AudioSpectrum\d\d(Left|Right))$/;

  function program(shader, combos, set, formats) {
    var vert = textFile('shaders/' + shader + '.vert'), frag = textFile('shaders/' + shader + '.frag');
    if (frag == null) return null;
    if (vert == null) vert = 'uniform mat4 g_ModelViewProjectionMatrix;\nattribute vec3 a_Position;\nattribute vec2 a_TexCoord;\nvarying vec2 v_TexCoord;\nvoid main(){ gl_Position = mul(vec4(a_Position, 1.0), g_ModelViewProjectionMatrix); v_TexCoord = a_TexCoord; }';
    var info = SceneGLSL.describe(vert, frag, textFile), d = Object.assign({}, info.combos);
    for (var c in combos) d[c.toUpperCase()] = combos[c];
    for (var u in info.uniforms) {
      var m = /^g_Texture(\d)$/.exec(u), meta = info.uniforms[u].meta;
      if (m && meta.combo && !(meta.combo.toUpperCase() in upper(combos))) d[meta.combo.toUpperCase()] = set[+m[1]] ? 1 : 0;
      if (m) d['TEX' + m[1] + 'FORMAT'] = formats(+m[1], meta);
    }
    var key = shader + JSON.stringify(d);
    if (!programs[key]) {
      var t = SceneGLSL.translate(vert, frag, d, textFile), p = link(t.vert, t.frag);
      programs[key] = { gl: p, info: info, raw: !p.u.g_ModelViewProjectionMatrix && !p.u.g_EffectModelViewProjectionMatrix, vars: t.uniforms, live: Object.keys(p.u).some(function (n) { return /^g_(Time|ParallaxPosition|Pointer\w+|Day[tT]ime|Frametime|Audio\w+)$/.test(n); }) };
    }
    return programs[key];
  }
  function upper(o) { var r = {}; for (var k in o) r[k.toUpperCase()] = o[k]; return r; }

  /** Prépare un effet : ses étapes, ses tampons, ses réglages. Un effet illisible est ignoré, le reste de la scène s'affiche. */
  function makeEffect(def, layer, index) {
    var e = jsonFile(def.file), fx = { layer: layer, name: def.name || (e && e.name) || '', file: def.file, passes: [], fbos: [], visible: null };
    if (!e) { note('Effet absent : ' + def.file); return null; }
    var consts = {}, props = {};
    fx.thing = new Proxy({}, {
      get: function (t, k) { if (k === 'visible') return fx.visible.value; if (k === 'name') return fx.name; if (k === 'getAnimation') return function () { for (var n in props) if (props[n].track) return props[n].track; return layer.api.getAnimation(); }; if (k === 'getMaterial') return function () { return fx.thing; }; return props[k] ? props[k].value : t[k]; },
      set: function (t, k, v) { if (k === 'visible') fx.visible.set(v); else if (props[k]) props[k].set(v); else t[k] = v; return true; }
    });
    var owner = { layer: layer, thing: fx.thing, name: layer.name };
    fx.visible = new Prop(def.visible, true, owner, 'visible');
    fx.fbos = (e.fbos || []).map(function (f) { return { name: f.name, scale: num(f.scale, 1) || 1 }; });
    (e.passes || []).forEach(function (p, i) {
      if (p.command) { fx.passes.push({ command: p.command, source: p.source, target: p.target }); return; }
      var mat = jsonFile(p.material), mp = mat && mat.passes && mat.passes[0];
      if (!mp) throw new Error('matériau absent ' + p.material);
      var own = (def.passes || [])[i] || {};
      fx.passes.push(makePass(mp, own, owner, props, p));
    });
    return fx;
  }

  function makePass(mp, own, owner, props, p) {
    var names = [], given = [], binds = {};
    (p.bind || []).forEach(function (b) { binds[b.index] = b.name; });
    for (var i = 0; i < 8; i++) { var o = (own.textures || [])[i], m = (mp.textures || [])[i]; names[i] = o || m || null; given[i] = !!(o || m); }
    var prog = program(mp.shader, Object.assign({}, mp.combos, own.combos), given, function (slot, meta) { var n = names[slot] || meta.default, t = slot && typeof n === 'string' ? texture(n) : null; return t ? t.format || 0 : 0; });
    if (!prog) throw new Error('effet sans programme ' + mp.shader);
    var pass = { prog: prog, textures: [], set: [], target: p.target || null, blending: mp.blending };
    var values = {}, k;
    for (k in mp.constantshadervalues || {}) values[k.toLowerCase()] = mp.constantshadervalues[k];
    for (k in own.constantshadervalues || {}) values[k.toLowerCase()] = own.constantshadervalues[k];
    for (var u in prog.info.uniforms) {
      var d = prog.info.uniforms[u], meta = d.meta, v = prog.vars[u], slot = /^g_Texture(\d)$/.exec(u);
      if (!v) continue;
      if (/^sampler/.test(v.type)) {
        var live = prog.gl.u[v.name]; if (!live) continue;
        var s = slot ? +slot[1] : 7, n = binds[s] || names[s] || (s > 0 && typeof meta.default === 'string' ? meta.default : null);
        pass.textures.push({ slot: s, loc: live.loc, name: n || (s === 0 ? 'previous' : 'util/black') });
        continue;
      }
      if (BUILTINS.test(u) && !meta.material) continue;
      var raw = meta.material !== undefined ? values[String(meta.material).toLowerCase()] : undefined;
      if (raw === undefined && meta.label) raw = values[String(meta.label).toLowerCase()];
      if (raw === undefined) raw = values[u.toLowerCase()];
      var n4 = { float: 1, int: 1, bool: 1, vec2: 2, vec3: 3, vec4: 4 }[v.type] || 1, zero = n4 === 1 ? 0 : new [0, 0, Vec2, Vec3, Vec4][n4](0);
      var base = meta.default !== undefined && meta.default !== null ? new Prop(meta.default, zero).value : zero;
      var prop = new Prop(raw, base, owner, String(meta.material || u));
      if (meta.material) props[meta.material] = prop;
      if (prog.gl.u[v.name]) pass.set.push({ u: prog.gl.u[v.name], type: v.type, prop: prop });
    }
    for (var b in prog.gl.u) if (BUILTINS.test(b) && !pass.set.some(function (q) { return q.u === prog.gl.u[b]; })) pass.set.push({ u: prog.gl.u[b], name: b });
    return pass;
  }

  function uniform(u, type, v) {
    if (typeof v === 'boolean') v = +v;
    var a = typeof v === 'object' && v ? v.toArray ? v.toArray() : v : null;
    switch (type) {
      case 'float': gl.uniform1f(u.loc, a ? a[0] : v); break;
      case 'int': case 'bool': gl.uniform1i(u.loc, a ? a[0] : v); break;
      case 'vec2': gl.uniform2fv(u.loc, a ? a.slice(0, 2) : [v, v]); break;
      case 'vec3': gl.uniform3fv(u.loc, a ? a.slice(0, 3) : [v, v, v]); break;
      case 'vec4': gl.uniform4fv(u.loc, a ? a.length < 4 ? a.concat([1, 1, 1, 1]).slice(0, 4) : a : [v, v, v, v]); break;
    }
  }
  function system(u, name, ctx) {
    var m = /^g_Texture(\d)(Resolution|Texel)$/.exec(name);
    if (m) { var t = ctx.bound[m[1]], r = t ? [t.w, t.h, t.iw, t.ih] : [ctx.w, ctx.h, ctx.w, ctx.h]; gl.uniform4fv(u.loc, m[2] === 'Texel' ? [1 / r[0], 1 / r[1], r[0], r[1]] : r); return; }
    m = /^g_AudioSpectrum(\d\d)/.exec(name);
    if (m) { gl.uniform1fv(u.loc, audio(+m[1]).left); return; }
    switch (name) {
      case 'g_Time': gl.uniform1f(u.loc, clock.t); break;
      case 'g_Frametime': gl.uniform1f(u.loc, clock.dt); break;
      case 'g_Daytime': case 'g_DayTime': gl.uniform1f(u.loc, engine.timeOfDay); break;
      case 'g_ModelViewProjectionMatrix': case 'g_EffectModelViewProjectionMatrix': case 'g_ViewProjectionMatrix': gl.uniformMatrix4fv(u.loc, false, ctx.mvp); break;
      case 'g_ModelViewProjectionMatrixInverse': case 'g_EffectModelViewProjectionMatrixInverse': gl.uniformMatrix4fv(u.loc, false, inv4(ctx.mvp)); break;
      case 'g_ModelMatrix': case 'g_ModelMatrixInverse': case 'g_LayerModelMatrix': case 'g_EffectTextureProjectionMatrix': case 'g_EffectTextureProjectionMatrixInverse':
        if (u.type === gl.FLOAT_MAT3) gl.uniformMatrix3fv(u.loc, false, [1, 0, 0, 0, 1, 0, 0, 0, 1]); else if (u.type === gl.FLOAT_MAT4) gl.uniformMatrix4fv(u.loc, false, identity()); break;
      case 'g_TexelSize': gl.uniform2f(u.loc, 1 / canvas.width, 1 / canvas.height); break;
      case 'g_TexelSizeHalf': gl.uniform2f(u.loc, 0.5 / canvas.width, 0.5 / canvas.height); break;
      case 'g_Screen': gl.uniform3f(u.loc, canvas.width, canvas.height, canvas.width / canvas.height); break;
      case 'g_ParallaxPosition': gl.uniform2f(u.loc, mouse.sx, 1 - mouse.sy); break;
      case 'g_PointerPosition': gl.uniform2f(u.loc, mouse.x, 1 - mouse.y); break;
      case 'g_PointerPositionLast': gl.uniform2f(u.loc, mouse.lx, 1 - mouse.ly); break;
      case 'g_PointerState': if (u.type === gl.FLOAT) gl.uniform1f(u.loc, +mouse.down); break;
      case 'g_EyePosition': gl.uniform3f(u.loc, 0, 0, 1); break;
      default: uniform(u, { 5126: 'float', 35664: 'vec2', 35665: 'vec3', 35666: 'vec4' }[u.type], 1);
    }
  }

  // ------------------------------------------------------------------ Étapes communes (composition finale, copie, halo lumineux)

  var VFIN = '#version 300 es\nprecision highp float;\nin vec3 a_Position;in vec2 a_TexCoord;uniform mat4 m;uniform vec4 uv;uniform vec4 uv2;out vec2 t;out vec2 s;void main(){gl_Position=m*vec4(a_Position.xy,0.0,1.0);s=gl_Position.xy*0.5+0.5;t=uv.xy+a_TexCoord.x*uv2.xy+a_TexCoord.y*uv2.zw;}';
  var fin, blendFin = {}, glow;
  function finalProgram(mode) {
    if (!mode) return fin || (fin = link(VFIN, '#version 300 es\nprecision highp float;in vec2 t;in vec2 s;uniform sampler2D a;uniform vec4 color;uniform float opaque;uniform float mask;out vec4 o;void main(){vec4 c=texture(a,t);if(mask>0.5)c=vec4(1.0,1.0,1.0,c.a);c.a=max(c.a,opaque);o=c*color;}'));
    if (!blendFin[mode]) {
      var t = SceneGLSL.translate('void main(){}', '#include "common_blending.h"\nuniform sampler2D a;uniform sampler2D b;uniform vec4 color;uniform float opaque;varying vec2 t;varying vec2 s;void main(){vec4 c=texture(a,t);c.a=max(c.a,opaque);c*=color;vec3 d=texture(b,s).rgb;gl_FragColor=vec4(ApplyBlending(' + (mode | 0) + ',d,c.rgb,c.a),1.0);}', {}, textFile);
      blendFin[mode] = link(VFIN, t.frag.replace('vec2 t;', 'in vec2 t;').replace('vec2 s;', 'in vec2 s;').replace(/\bt = vec2\(0\);\n?/, '').replace(/\bs = vec2\(0\);\n?/, ''));
    }
    return blendFin[mode];
  }
  var bg = null;
  function grab() { // copie de ce qui est déjà à l'écran
    if (!bg || bg.pw !== canvas.width || bg.ph !== canvas.height) { free(bg); bg = target(canvas.width, canvas.height); }
    gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, bg.tex);
    gl.copyTexSubImage2D(gl.TEXTURE_2D, 0, 0, 0, 0, 0, canvas.width, canvas.height);
    return bg;
  }
  function blend(mode) {
    if (mode === 'none') { gl.disable(gl.BLEND); return; }
    gl.enable(gl.BLEND);
    if (mode === 'additive') gl.blendFuncSeparate(gl.SRC_ALPHA, gl.ONE, gl.ONE, gl.ONE); else gl.blendFuncSeparate(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
  }
  function drawTexture(p, tex, matrix, m, o) {
    gl.useProgram(p.p);
    gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, tex); gl.uniform1i(p.u.a.loc, 0);
    if (p.u.b) { gl.activeTexture(gl.TEXTURE1); gl.bindTexture(gl.TEXTURE_2D, o.behind); gl.uniform1i(p.u.b.loc, 1); }
    gl.uniformMatrix4fv(p.u.m.loc, false, matrix);
    if (p.u.uv) gl.uniform4fv(p.u.uv.loc, o.uv || [0, 0, 0, 0]);
    if (p.u.uv2) gl.uniform4fv(p.u.uv2.loc, o.uv2 || [1, 0, 0, 1]);
    if (p.u.color) gl.uniform4fv(p.u.color.loc, o.color || [1, 1, 1, 1]);
    if (p.u.opaque) gl.uniform1f(p.u.opaque.loc, o.opaque ? 1 : 0);
    if (p.u.mask) gl.uniform1f(p.u.mask.loc, o.mask ? 1 : 0);
    drawMesh(m);
  }

  // ================================================================== Éléments de la scène

  var UTIL = { 'composelayer': { passthrough: true }, 'projectlayer': { passthrough: true }, 'fullscreenlayer': { passthrough: true, fullscreen: true }, 'solidlayer': { solidlayer: true } };
  var ortho = identity(), pixels = 1, view = { x: 0, y: 0, w: 1, h: 1 }, quality = 1;

  function build(def) {
    var l = { def: def, id: def.id, name: String(def.name || ''), p: {}, effects: [], parent: null, w: 0, h: 0, rts: {}, ready: -1 };
    function P(n, d) { l.p[n] = new Prop(def[n], d, l, n); }
    P('origin', new Vec3(0)); P('scale', new Vec3(1)); P('angles', new Vec3(0)); P('visible', true); P('alpha', 1); P('color', new Vec3(1)); P('brightness', 1);
    l.p.parallaxDepth = new Prop(def.parallaxDepth, new Vec2(1), l, 'parallaxDepth');
    l.blendMode = num(def.colorBlendMode, 0) | 0;
    var size = def.size !== undefined ? new Prop(def.size, new Vec2(0)).value : null;
    if (def.image) {
      var model = jsonFile(def.image), util = /^models\/util\/(\w+)\.json$/.exec(def.image);
      if (!model && util) model = UTIL[util[1]];
      if (!model) { note('Image absente : ' + def.image); return null; }
      var mat = model.material ? jsonFile(model.material) : null, mp = Object.assign({}, mat && mat.passes && mat.passes[0]);
      if (def.instance) { mp.textures = (def.instance.textures || []).map(function (t, i) { return t || (mp.textures || [])[i]; }); mp.combos = Object.assign({}, mp.combos, def.instance.combos); }
      l.blending = mp.blending || 'translucent';
      l.solid = !!model.solidlayer;
      l.passthrough = !!model.passthrough || mp.textures && mp.textures[0] === '_rt_FullFrameBuffer';
      l.fullscreen = !!model.fullscreen;
      l.copies = !(def.copybackground === false);
      var name = mp.textures && mp.textures[0];
      l.texName = name || null;
      l.tex = l.solid ? texture('util/white') : l.passthrough ? null : name && name[0] === '_' ? null : texture(name);
      if (!l.tex && !l.passthrough && !(name && name[0] === '_')) { l.tex = null; if (!(name && name[0] === '$')) return finish(l, true); }
      l.w = size && size.x || num(model.width) || l.tex && l.tex.iw || 1; l.h = size && size.y || num(model.height) || l.tex && l.tex.ih || 1;
      if (l.fullscreen) { l.w = W; l.h = H; }
      if (l.tex && l.tex.frames) l.sprite = new Sprite(l.tex);
      if (model.puppet) try { l.puppet = readPuppet(model.puppet, def.animationlayers); } catch (e) { note('Personnage animé « ' + l.name + ' » : ' + e.message); }
      // Matériau particulier de l'auteur : c'est la première étape du calque.
      if (mp.shader && !/^generic/.test(mp.shader) && !l.passthrough && !l.solid && textFile('shaders/' + mp.shader + '.frag'))
        try { l.effects.push({ name: '', passes: [makePass(Object.assign({}, mp, { textures: [null].concat((mp.textures || []).slice(1)) }), {}, { layer: l, name: l.name }, {}, {})], fbos: [], visible: new Prop(true, true), thing: {} }); } catch (e) { note('Matériau « ' + mp.shader + ' » : ' + e.message); }
    } else if (def.text !== undefined) {
      l.isText = true; P('text', ''); P('pointsize', 32);
      l.box = size || new Vec2(0); l.pad = new Prop(def.padding, new Vec2(0)).value; if (typeof l.pad === 'number') l.pad = new Vec2(l.pad);
      l.spacing = new Prop(def.spacing, new Vec2(0)).value;
      l.halign = new Prop(def.horizontalalign, 'center').value; l.valign = new Prop(def.verticalalign, 'center').value;
      l.font = fontOf(new Prop(def.font, '').value);
      l.sample = def.text && typeof def.text === 'object' ? String(userText(def.text)) : String(def.text);
      l.w = l.box.x; l.h = l.box.y; l.blending = 'translucent';
    } else if (def.particle) {
      l.blending = 'particles';
      try { l.particles = new Particles(def.particle, l, def.instanceoverride, 0); } catch (e) { note('Particules « ' + def.particle + ' » : ' + e.message); }
    } else if (def.shape) {
      l.solid = true; l.shape = true; l.blending = 'additive'; l.tex = fromPixels(1, 1, new Uint8Array([255, 255, 255, 0]), true);
      l.w = size && size.x || 1024; l.h = size && size.y || 1024;
      // Forme libre : les quatre coins de l'effet donnent l'emplacement, le calque couvre toute la scène.
      if (!size) { l.w = W; l.h = H; }
    } else l.group = true;
    return finish(l, false);
  }
  function userText(v) { var r = userValue(v); return r === undefined || r === null ? '' : r; }

  function finish(l, empty) {
    l.empty = empty; l.api = layerApi(l);
    if (!empty) (l.def.effects || []).forEach(function (e, i) {
      try { var fx = makeEffect(e, l, i); if (fx) l.effects.push(fx); } catch (x) { note('Effet « ' + e.file + ' » ignoré : ' + x.message); }
    });
    if (l.id !== undefined) byId[l.id] = l;
    if (!(l.name in byName)) byName[l.name] = l;
    if (l.w && !l.isText) l.quad = quad(l.w, l.h);
    return l;
  }

  /** Planche animée : image courante et commandes pour les scripts. */
  function Sprite(t) { this.t = t; this.time = 0; this.rate = 1; this.playing = true; this.frameCount = t.frames.length; }
  Sprite.prototype = {
    play: function () { this.playing = true; }, pause: function () { this.playing = false; }, stop: function () { this.playing = false; this.time = 0; }, isPlaying: function () { return this.playing; },
    setFrame: function (f) { this.time = this.t.frames[Math.max(0, Math.min(this.frameCount - 1, f | 0))].at; touch(); },
    getFrame: function () { var t = (this.time % this.t.duration + this.t.duration) % this.t.duration, f = this.t.frames, i = f.length - 1; while (i > 0 && f[i].at > t) i--; return i; },
    step: function (dt) { if (!this.playing || !this.rate) return; var a = this.getFrame(); this.time += dt * this.rate; if (a !== this.getFrame()) touch(); },
    frame: function () { return this.t.frames[this.getFrame()]; }
  };

  function shown(l) { for (var n = 0; l && n < 32; l = l.parent, n++) if (!l.p.visible.value) return false; return true; }

  function worldOf(l, depth) {
    if (l.stamp === clock.frame) return l.world;
    var o = l.p.origin.value, s = l.p.scale.value, a = l.p.angles.value;
    var m = trs([o.x, o.y, 0], [a.x, a.y, a.z], [s.x, s.y, s.z || 1]);
    if (l.parent && depth < 32) m = mul4(worldOf(l.parent, depth + 1), m);
    l.world = m; l.stamp = clock.frame;
    return m;
  }
  function placed(l) { // position finale, décalage de profondeur (souris) compris
    if (l.fullscreen) return trs([W / 2, H / 2, 0], [0, 0, 0], [1, 1, 1]);
    var m = worldOf(l, 0), d = l.p.parallaxDepth.value;
    var align = String(l.def.alignment || 'center'), ax = /left/.test(align) ? l.w / 2 : /right/.test(align) ? -l.w / 2 : 0, ay = /top/.test(align) ? -l.h / 2 : /bottom/.test(align) ? l.h / 2 : 0;
    if (l.def.image && (ax || ay)) m = mul4(m, trs([ax, ay, 0], [0, 0, 0], [1, 1, 1]));
    if (!parallax.on || !d.x && !d.y) return m;
    m = new Float32Array(m);
    m[12] += (m[12] - W / 2 + (0.5 - mouse.sx) * W * parallax.influence) * d.x * parallax.amount;
    m[13] += (m[13] - H / 2 + (mouse.sy - 0.5) * H * parallax.influence) * d.y * parallax.amount;
    return m;
  }
  var parallax = { on: false, amount: 0.5, influence: 0.5, delay: 0.1 };
  function worldMouse() { var X = mouse.x * canvas.width, Y = mouse.y * canvas.height; return [(X - view.x) / view.w * W, H - (Y - view.y) / view.h * H]; }
  function scaleOf(m) { return Math.max(Math.hypot(m[0], m[1]), Math.hypot(m[4], m[5])) * pixels; }

  // ------------------------------------------------------------------ Textes

  var fonts = {}, pen = document.createElement('canvas').getContext('2d', { willReadFrequently: false });
  function fontOf(name) {
    if (!name) return '"Segoe UI"';
    if (fonts[name.toLowerCase()]) return '"' + fonts[name.toLowerCase()] + '"';
    var n = name.split('/').pop().replace(/\.\w+$/, '').replace(/^systemfont_/, '').replace(/_/g, ' ');
    return '"' + n.replace(/"/g, '') + '", "Segoe UI"';
  }
  function emOf(l) { return l.p.pointsize.value * 300 / 72; } // les tailles de l'éditeur sont en points, à 300 points par pouce
  function drawText(l, k) {
    var value = String(l.p.text.value), c = l.p.color.value, b = l.p.brightness.value, outline = new Prop(l.def.outline, false).value, shadow = new Prop(l.def.dropshadow, false).value;
    k = Math.max(0.05, Math.min(6, k));
    var key = value + '|' + k.toFixed(2) + '|' + l.p.pointsize.value + (outline || shadow ? c : '');
    if (l.textKey === key && l.base) return false;
    l.textKey = key;
    var em = emOf(l), lines = value.split(/\r?\n/), style = em * k + 'px ' + l.font, spacing = (l.spacing.x || 0) * k;
    pen.font = style; pen.letterSpacing = spacing + 'px';
    if (l.def.limitwidth && num(l.def.maxwidth) > 0) {
      var max = num(l.def.maxwidth) * k, out = [];
      lines.forEach(function (s) { var cur = ''; s.split(' ').forEach(function (w) { var t = cur ? cur + ' ' + w : w; if (cur && pen.measureText(t).width > max) { out.push(cur); cur = w; } else cur = t; }); out.push(cur); });
      lines = l.def.limitrows && num(l.def.maxrows) > 0 ? out.slice(0, num(l.def.maxrows)) : out;
    }
    var wide = 0, mt = pen.measureText('Hg'), up = mt.fontBoundingBoxAscent, down = mt.fontBoundingBoxDescent, row = up + down + (l.spacing.y || 0) * k;
    lines.forEach(function (s) { wide = Math.max(wide, pen.measureText(s).width); });
    var tall = up + down + row * (lines.length - 1), px = Math.max(l.pad.x * k, em * k * 0.2), py = Math.max(l.pad.y * k, em * k * 0.1);
    var w = Math.ceil(Math.max(l.box.x * k, wide + 2 * px)), h = Math.ceil(Math.max(l.box.y * k, tall + 2 * py));
    if (Math.max(w, h) > MAX) { var f = MAX / Math.max(w, h) * 0.98; l.textKey = null; return drawText(l, k * f); }
    pen.canvas.width = w; pen.canvas.height = h;
    pen.font = style; pen.letterSpacing = spacing + 'px'; pen.textBaseline = 'alphabetic';
    l.alphaOnly = !outline && !shadow;
    function css(v, m) { return 'rgb(' + [v.x, v.y, v.z].map(function (q) { return Math.round(255 * Math.max(0, Math.min(1, q * m))); }).join(',') + ')'; }
    var color = l.alphaOnly ? '#fff' : css(c, b);
    if (shadow) { var so = new Prop(l.def.dropshadowoffset, new Vec2(0)).value; pen.shadowColor = css(new Prop(l.def.dropshadowcolor, new Vec3(0)).value, 1); pen.shadowBlur = num(l.def.dropshadowsize, 2) * k; pen.shadowOffsetX = so.x * k; pen.shadowOffsetY = -so.y * k; }
    var x0 = l.halign === 'left' ? px : l.halign === 'right' ? w - px : w / 2, y0 = (l.valign === 'top' ? py : l.valign === 'bottom' ? h - py - tall : (h - tall) / 2) + up;
    pen.textAlign = l.halign === 'left' ? 'left' : l.halign === 'right' ? 'right' : 'center';
    lines.forEach(function (s, i) {
      if (outline) { pen.lineJoin = 'round'; pen.lineWidth = 2 * num(l.def.outlinethickness, 1) * k; pen.strokeStyle = css(new Prop(l.def.outlinecolor, new Vec3(0)).value, 1); pen.strokeText(s, x0, y0 + i * row); }
      pen.fillStyle = color; pen.fillText(s, x0, y0 + i * row);
    });
    if (!l.base) l.base = { tex: gl.createTexture(), format: 0 };
    gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, l.base.tex);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, pen.canvas);
    params(null, true, false, false);
    var lw = w / k, lh = h / k;
    if (Math.abs(lw - l.w) > 0.01 || Math.abs(lh - l.h) > 0.01 || !l.quad) {
      // Plus large que la boîte prévue : on s'étend du côté opposé à l'alignement.
      l.shift = [l.halign === 'left' ? (lw - l.box.x) / 2 : l.halign === 'right' ? (l.box.x - lw) / 2 : 0, l.valign === 'top' ? (l.box.y - lh) / 2 : l.valign === 'bottom' ? (lh - l.box.y) / 2 : 0];
      l.w = lw; l.h = lh; l.quad = quad(lw, lh);
    }
    l.base.w = l.base.iw = lw; l.base.h = l.base.ih = lh; l.base.pw = w; l.base.ph = h;
    return true;
  }

  // ------------------------------------------------------------------ Personnages articulés (.mdl)

  function readPuppet(name, animationlayers) {
    var raw = file(name);
    if (!raw) throw new Error('modèle absent');
    var v = new DataView(raw.buffer, raw.byteOffset, raw.byteLength), o = 0, end = raw.length;
    function u32() { var r = v.getUint32(o, true); o += 4; return r; }
    function f32() { var r = v.getFloat32(o, true); o += 4; return r; }
    function str() { var b = o; while (o < end && raw[o]) o++; var s = texts.decode(raw.subarray(b, o)); o++; return s; }
    function find(t, from) { for (var i = from; i < end - t.length; i++) { var k = 0; while (k < t.length && raw[i + k] === t.charCodeAt(k)) k++; if (k === t.length) return i; } return -1; }
    if (str().indexOf('MDLV') !== 0) throw new Error('modèle inconnu');
    u32(); u32(); u32(); str(); u32();
    var bytes = u32(), stride = 52, skip = 0;
    if (bytes === 0) { while (o < end && bytes !== 0x0180000F) bytes = u32(); bytes = u32(); stride = 80; skip = 28; }
    else if (bytes === 0x01800009) bytes = u32();
    if (bytes % stride || o + bytes > end) throw new Error('sommets illisibles');
    var n = bytes / stride, m = { n: n, pos: new Float32Array(n * 3), uv: new Float32Array(n * 2), bone: new Uint32Array(n * 4), weight: new Float32Array(n * 4), bones: [], clips: [], layers: [] }, i, k;
    for (i = 0; i < n; i++) {
      for (k = 0; k < 3; k++) m.pos[i * 3 + k] = f32();
      o += skip;
      for (k = 0; k < 4; k++) m.bone[i * 4 + k] = u32();
      for (k = 0; k < 4; k++) m.weight[i * 4 + k] = f32();
      m.uv[i * 2] = f32(); m.uv[i * 2 + 1] = f32();
    }
    var ib = u32(), index = new Uint16Array(raw.slice(o, o + ib).buffer); o += ib;
    o = find('MDLS', o);
    if (o < 0) throw new Error('squelette absent');
    var mdls = parseInt(str().slice(4), 10); u32();
    var count = v.getUint16(o, true); o += 4;
    for (i = 0; i < count; i++) {
      str(); u32(); var parent = v.getInt32(o, true); o += 4; var sz = u32(); if (sz !== 64) throw new Error('os illisible');
      var t = new Float32Array(16); for (k = 0; k < 16; k++) t[k] = f32();
      str();
      m.bones.push({ parent: parent, local: t });
    }
    m.bones.forEach(function (b) { b.bind = b.parent >= 0 && m.bones[b.parent] && m.bones[b.parent].bind ? mul4(m.bones[b.parent].bind, b.local) : b.local; b.inv = inv4(b.bind); });
    var at = find('MDLA', o);
    if (at >= 0) {
      o = at; str(); var stop = Math.min(end, u32() || end); u32();
      while (o < end - 24) {
        // Chaque animation est repérée par son mode (« loop »…), son nom et son numéro sont juste avant.
        var hit = [find('\0loop\0', o), find('\0mirror\0', o), find('\0single\0', o)].filter(function (x) { return x >= 0; }).sort(function (a, b) { return a - b; })[0];
        if (hit === undefined) break;
        var q = hit; while (q > o && raw[q - 1]) q--;
        var clip = { id: v.getInt32(q - 8, true), name: texts.decode(raw.subarray(q, hit)), frames: [] };
        o = hit + 1; clip.mode = str(); clip.fps = f32(); clip.length = u32(); u32(); var bn = u32();
        if (bn > 4096 || bn < 1) break;
        for (i = 0; i < bn; i++) {
          u32(); var bz = u32();
          if (o + bz > end) { bz = 0; }
          var f = new Float32Array(bz / 4); for (k = 0; k < f.length; k++) f[k] = f32();
          clip.frames.push(f);
        }
        m.clips.push(clip);
      }
    }
    (animationlayers || []).forEach(function (a) {
      var c = m.clips.filter(function (x) { return x.id === a.animation; })[0];
      if (!c) return;
      m.layers.push({ clip: c, name: a.name || c.name, rate: new Prop(a.rate, 1).value, blend: new Prop(a.blend, 1), visible: new Prop(a.visible, true), additive: !!a.additive, time: 0, frameCount: c.length, playing: true,
        play: function () { this.playing = true; }, pause: function () { this.playing = false; }, stop: function () { this.playing = false; this.time = 0; }, isPlaying: function () { return this.playing; }, getFrame: function () { return this.time * c.fps; }, setFrame: function (x) { this.time = x / c.fps; } });
    });
    m.data = new Float32Array(n * 5);
    for (i = 0; i < n; i++) m.data.set([m.pos[i * 3], m.pos[i * 3 + 1], 0, m.uv[i * 2], m.uv[i * 2 + 1]], i * 5);
    m.mesh = mesh(m.data, index);
    return m;
  }
  function frameAt(clip, time) {
    var n = Math.max(1, clip.length), f = time * clip.fps;
    if (clip.mode === 'single') return Math.max(0, Math.min(f, n));
    if (clip.mode === 'mirror') { f = (f % (2 * n) + 2 * n) % (2 * n); return f > n ? 2 * n - f : f; }
    return (f % n + n) % n;
  }
  function movePuppet(m, dt) {
    if (!m.layers.length) return;
    var world = [], pose = [], any = false;
    m.layers.forEach(function (a) { if (a.playing) a.time += dt * a.rate; });
    m.bones.forEach(function (b, i) {
      var p = null;
      m.layers.forEach(function (a) {
        var d = a.clip.frames[i], w = num(a.blend.value, 1);
        if (!a.visible.value || !d || d.length < 9 || !w) return;
        var f = frameAt(a.clip, a.time), last = d.length / 9 - 1, f0 = Math.min(last, Math.floor(f)), f1 = Math.min(last, f0 + 1), t = f - Math.floor(f), v = [];
        for (var k = 0; k < 9; k++) v[k] = d[f0 * 9 + k] * (1 - t) + d[f1 * 9 + k] * t;
        if (!p) { p = v; return; }
        for (k = 0; k < 9; k++) p[k] = a.additive ? k < 6 ? p[k] + (v[k] - d[k]) * w : p[k] * (1 + (v[k] / (d[k] || 1) - 1) * w) : p[k] + (v[k] - p[k]) * w;
      });
      pose[i] = p ? trs([p[0], p[1], p[2]], [p[3], p[4], p[5]], [p[6], p[7], p[8]]) : b.local;
      if (p) any = true;
      world[i] = b.parent >= 0 && world[b.parent] ? mul4(world[b.parent], pose[i]) : pose[i];
    });
    if (!any) return;
    var skin = m.bones.map(function (b, i) { return mul4(world[i], b.inv); });
    for (var i = 0; i < m.n; i++) {
      var x = m.pos[i * 3], y = m.pos[i * 3 + 1], z = m.pos[i * 3 + 2], X = 0, Y = 0, W0 = 0;
      for (var k = 0; k < 4; k++) { var w = m.weight[i * 4 + k], s = w > 0 && skin[m.bone[i * 4 + k]]; if (!s) continue; W0 += w; X += w * (s[0] * x + s[4] * y + s[8] * z + s[12]); Y += w * (s[1] * x + s[5] * y + s[9] * z + s[13]); }
      m.data[i * 5] = W0 ? X / W0 : x; m.data[i * 5 + 1] = W0 ? Y / W0 : y;
    }
    gl.bindBuffer(gl.ARRAY_BUFFER, m.mesh.vbo); gl.bufferSubData(gl.ARRAY_BUFFER, 0, m.data);
  }

  // ------------------------------------------------------------------ Particules

  var VPART = '#version 300 es\nprecision highp float;layout(location=0) in vec2 c;layout(location=1) in vec4 p;layout(location=2) in vec4 r;layout(location=3) in vec4 col;layout(location=4) in vec4 uvr;uniform mat4 m;out vec2 t;out vec4 k;' +
    'void main(){vec2 q=c*p.zw;vec2 w=vec2(q.x*r.x-q.y*r.y,q.x*r.y+q.y*r.x);gl_Position=m*vec4(p.xy+w,0.0,1.0);t=uvr.xy+(vec2(c.x,-c.y)+0.5)*uvr.zw;k=col;}';
  var FPART = '#version 300 es\nprecision highp float;in vec2 t;in vec4 k;uniform sampler2D a;uniform float gain;uniform int fmt;out vec4 o;void main(){vec4 c=texture(a,t);if(fmt==9)c=vec4(1.0,1.0,1.0,c.r);else if(fmt==8)c=c.rrrg;o=vec4(c.rgb*k.rgb*gain,clamp(c.a*k.a,0.0,1.0));}';
  var partProg = null, MAXP = 6000;

  function vec(v, d) { if (v === undefined || v === null) v = d; if (typeof v === 'number') return [v, v, v]; v = String(v).trim().split(/\s+/).map(Number); while (v.length < 3) v.push(0); return v; }
  function between(a, b, e) { var t = Math.random(); if (e && e !== 1) t = Math.pow(t, e); return a + (b - a) * t; }

  function Particles(name, layer, over, depth) {
    var d = jsonFile(name);
    if (!d) throw new Error('description absente');
    this.def = d; this.layer = layer; this.list = []; this.t = 0; this.depth = depth;
    over = over || {};
    function o(k, f) { return over[k] === undefined || over[k] === null ? f : new Prop(over[k], f).value; }
    this.over = { count: o('count', 1), rate: o('rate', 1), life: o('lifetime', 1), size: o('size', 1), speed: o('speed', 1), alpha: o('alpha', 1), color: over.colorn !== undefined ? new Prop(over.colorn, new Vec3(1)).value : over.color !== undefined ? new Prop(over.color, new Vec3(255)).value.divide(255) : null };
    var mat = jsonFile(d.material), mp = mat && mat.passes && mat.passes[0] || {};
    this.tex = texture(mp.textures && mp.textures[0] || 'particle/halo') || texture('particle/halo');
    this.additive = mp.blending === 'additive';
    var cs = mp.constantshadervalues || {}; this.gain = num(cs.ui_editor_properties_overbright !== undefined ? cs.ui_editor_properties_overbright : cs.overbright, 1);
    this.max = Math.max(1, Math.min(MAXP, Math.round(num(d.maxcount, 100) * this.over.count)));
    var self = this;
    this.cps = []; for (var i = 0; i < 8; i++) this.cps.push([0, 0, 0]);
    this.cpDefs = (d.controlpoint || []).map(function (c) { var id = num(c.id), f = num(c.flags), p = over['controlpoint' + id]; return { id: id, flags: f, offset: vec(p && typeof p === 'object' ? p.value : p, c.offset || 0) }; });
    this.emitters = (d.emitter || []).map(function (e) { return { e: e, due: 0, burst: num(e.instantaneous), t: 0 }; });
    this.init = d.initializer || []; this.ops = d.operator || [];
    var r = (d.renderer || [])[0] || {}; this.renderer = r.name || 'sprite'; this.trail = num(r.length, 0.05); this.trailMax = num(r.maxlength, 10);
    this.children = [];
    if (depth < 3) (d.children || []).forEach(function (c) {
      if (!c || !c.name) return;
      try {
        if (!c.type || c.type === 'static') { var p = new Particles(c.name, layer, over, depth + 1); p.offset = vec(c.origin, 0); self.children.push(p); }
        else if (c.type === 'eventfollow' || c.type === 'eventspawn' || c.type === 'eventdeath') { var tpl = { name: c.name, type: c.type, max: Math.min(80, num(c.maxcount, 20)), chance: num(c.probability, 1) }; new Particles(c.name, layer, null, depth + 1); (self.events = self.events || []).push(tpl); }
      } catch (e) { note('Particules « ' + c.name + ' » : ' + e.message); }
    });
    this.live = []; // systèmes lancés par une particule
    var warm = Math.min(60, num(d.starttime)); if (warm > 0) { var step = Math.max(1 / 20, warm / 250); for (var s = 0; s < warm; s += step) this.step(step); }
  }
  Particles.prototype = {
    spawn: function (e) {
      var d = e.e, p = { x: 0, y: 0, z: 0, vx: 0, vy: 0, vz: 0, age: 0, life: 1, size: 20, rot: 0, spin: 0, a: 1, r: 1, g: 1, b: 1, s: Math.random(), s2: Math.random(), s3: Math.random() };
      var o = vec(d.origin, 0), dir = vec(d.directions, '1 1 0'), x, y, z;
      if (d.name === 'boxrandom') {
        var mx = vec(d.distancemax, 256), mn = vec(d.distancemin, 0), g = function (i) { var v = between(mn[i], mx[i]); return Math.random() < 0.5 ? -v : v; };
        x = g(0) * dir[0]; y = g(1) * dir[1]; z = 0;
        if (d.directions === undefined) { x = g(0); y = g(1); }
      } else {
        var a = Math.random() * Math.PI * 2, q = between(num(vec(d.distancemin, 0)[0]), num(vec(d.distancemax, 256)[0]));
        x = Math.cos(a) * q * dir[0]; y = Math.sin(a) * q * dir[1]; z = 0;
      }
      var sg = vec(d.sign, 0); if (sg[0]) x = Math.abs(x) * Math.sign(sg[0]); if (sg[1]) y = Math.abs(y) * Math.sign(sg[1]);
      var cp = this.cps[num(d.controlpoint)] || [0, 0, 0], l = Math.hypot(x, y) || 1, sp = between(num(d.speedmin), num(d.speedmax));
      p.vx = x / l * sp; p.vy = y / l * sp;
      p.x = x + o[0] + cp[0]; p.y = y + o[1] + cp[1]; p.z = z;
      if (this.offset) { p.x += this.offset[0]; p.y += this.offset[1]; }
      for (var i = 0; i < this.init.length; i++) {
        var n = this.init[i], A, B, t;
        switch (n.name) {
          case 'lifetimerandom': p.life = between(num(n.min, 0), num(n.max, 1), n.exponent); break;
          case 'sizerandom': p.size = between(num(n.min, 0), num(n.max, 20), n.exponent); break;
          case 'alpharandom': p.a = between(num(n.min, 0.05), num(n.max, 1), n.exponent); break;
          case 'velocityrandom': A = vec(n.min, '-32 -32 0'); B = vec(n.max, '32 32 0'); p.vx += between(A[0], B[0], n.exponent); p.vy += between(A[1], B[1], n.exponent); break;
          case 'rotationrandom': A = vec(n.min, 0); B = vec(n.max, '0 0 6.28318'); p.rot = between(A[2], B[2], n.exponent); break;
          case 'angularvelocityrandom': A = vec(n.min, '0 0 -5'); B = vec(n.max, '0 0 5'); p.spin = between(A[2], B[2], n.exponent); break;
          case 'colorrandom': A = vec(n.min, 0); B = vec(n.max, '255 255 255'); t = Math.random(); p.r = (A[0] + (B[0] - A[0]) * t) / 255; p.g = (A[1] + (B[1] - A[1]) * t) / 255; p.b = (A[2] + (B[2] - A[2]) * t) / 255; break;
          case 'hsvcolorrandom': var h = between(num(n.huemin, 0), num(n.huemax, 360)) / 360, c = WEColor.hsv2rgb(new Vec3(h, between(num(n.saturationmin, 1), num(n.saturationmax, 1)), between(num(n.valuemin, 1), num(n.valuemax, 1)))); p.r = c.x; p.g = c.y; p.b = c.z; break;
          case 'colorlist': if (n.colors && n.colors.length) { A = vec(n.colors[Math.random() * n.colors.length | 0], 255); p.r = A[0] / 255; p.g = A[1] / 255; p.b = A[2] / 255; } break;
          case 'turbulentvelocityrandom': t = between(num(n.speedmin, 100), num(n.speedmax, 250)); A = flow(this.t * num(n.timescale, 1) * 0.1 + p.s * num(n.phasemax, 0.1), p.s2 * num(n.scale, 1)); B = vec(n.offset, 0); var ang = A * Math.min(1, num(n.scale, 1)) * Math.PI + (B[2] || 0), f = vec(n.forward, '0 1 0'); p.vx += (f[0] * Math.cos(ang) - f[1] * Math.sin(ang)) * t; p.vy += (f[0] * Math.sin(ang) + f[1] * Math.cos(ang)) * t; break;
          case 'positionoffsetrandom': t = num(n.distance, 0); p.x += between(-t, t); p.y += between(-t, t); break;
        }
      }
      p.life = Math.max(0.01, p.life * this.over.life); p.size *= this.over.size; p.a *= this.over.alpha; p.vx *= this.over.speed; p.vy *= this.over.speed;
      if (this.over.color) { p.r = this.over.color.x; p.g = this.over.color.y; p.b = this.over.color.z; }
      p.frame = Math.random();
      this.list.push(p);
      this.event('eventspawn', p); this.event('eventfollow', p);
    },
    event: function (type, p) {
      var self = this;
      (this.events || []).forEach(function (e) {
        if (e.type !== type || self.live.length >= e.max || Math.random() > e.chance) return;
        var c = new Particles(e.name, self.layer, null, self.depth + 1);
        c.follow = type === 'eventfollow' ? p : null; c.at = { x: p.x, y: p.y };
        self.live.push(c);
      });
    },
    step: function (dt) {
      this.t += dt;
      var self = this, i, p, k;
      this.cpDefs.forEach(function (c) {
        var r = self.cps[c.id]; if (!r) return;
        r[0] = c.offset[0]; r[1] = c.offset[1];
        if ((c.flags & 1 || c.flags & 2) && self.layer && self.layer.world) {
          var q = c.flags & 1 ? worldMouse() : [c.offset[0], c.offset[1]];
          if (c.flags & 1 && !mouse.seen) q = [-1e6, -1e6];
          var v = inv4(self.layer.world); r[0] = v[0] * q[0] + v[4] * q[1] + v[12]; r[1] = v[1] * q[0] + v[5] * q[1] + v[13];
        }
      });
      this.emitters.forEach(function (e) {
        var d = e.e; e.t += dt;
        if (e.t < num(d.delay) || num(d.duration) > 0 && e.t > num(d.duration) + num(d.delay)) return;
        while (e.burst > 0) { e.burst--; if (self.list.length < self.max) self.spawn(e); }
        e.due += dt * num(d.rate, 5) * self.over.rate;
        while (e.due >= 1) { e.due--; if (self.list.length < self.max) self.spawn(e); }
      });
      var L = this.list, n = 0;
      for (i = 0; i < L.length; i++) {
        p = L[i]; p.age += dt;
        if (p.age >= p.life) { this.event('eventdeath', p); p.dead = true; continue; }
        for (k = 0; k < this.ops.length; k++) this.operate(this.ops[k], p, dt);
        L[n++] = p;
      }
      L.length = n;
      this.children.forEach(function (c) { c.step(dt); });
      for (i = this.live.length - 1; i >= 0; i--) { var c = this.live[i]; c.step(dt); if (c.follow) { if (c.follow.dead) c.follow = null; else { c.at.x = c.follow.x; c.at.y = c.follow.y; } } else if (!c.list.length) this.live.splice(i, 1); }
    },
    operate: function (o, p, dt) {
      var g, m, s, t, c;
      switch (o.name) {
        case 'movement': g = o.g || (o.g = vec(o.gravity, 0)); t = num(o.drag); p.vx += (g[0] - p.vx * t) * dt; p.vy += (g[1] - p.vy * t) * dt; p.x += p.vx * dt; p.y += p.vy * dt; break;
        case 'angularmovement': g = o.g || (o.g = vec(o.force, 0)); p.spin += (g[2] - p.spin * num(o.drag)) * dt; p.rot += p.spin * dt; break;
        case 'turbulence': m = o.m || (o.m = vec(o.mask, '1 1 0')); s = num(o.scale, 0.01); t = num(o.speedmin, 500) + (num(o.speedmax, 1000) - num(o.speedmin, 500)) * p.s; c = this.t * num(o.timescale, 1) * 0.2 + p.s2 * num(o.phasemax) + p.s3 * 7; p.vx += flow(p.x * s, p.y * s + c) * t * m[0] * dt; p.vy += flow(p.y * s + 31.7, p.x * s - c) * t * m[1] * dt; break;
        case 'vortex': case 'vortex_v2': c = this.cps[num(o.controlpoint)]; var dx = p.x - c[0], dy = p.y - c[1], q = Math.hypot(dx, dy) || 1, ri = num(o.distanceinner, 500), ro = num(o.distanceouter, 650), sp = q < ri ? num(o.speedinner, 2500) : q > ro ? num(o.speedouter) : num(o.speedinner, 2500) + (num(o.speedouter) - num(o.speedinner, 2500)) * (q - ri) / (ro - ri || 1); g = vec(o.axis, '0 0 1')[2] < 0 ? -1 : 1; p.vx += -dy / q * sp * dt * g; p.vy += dx / q * sp * dt * g; break;
        case 'controlpointattract': c = this.cps[num(o.controlpoint)]; g = o.g || (o.g = vec(o.origin, 0)); var ax = c[0] + g[0] - p.x, ay = c[1] + g[1] - p.y, l = Math.hypot(ax, ay); if (l < num(o.threshold, 512) && l > 0.001) { p.vx += ax / l * num(o.scale, 512) * dt; p.vy += ay / l * num(o.scale, 512) * dt; } break;
      }
    },
    look: function (p, r) { // aspect à l'instant présent : transparence, taille, couleur
      var u = p.age / p.life, a = p.a, s = p.size, x = p.x, y = p.y, R = p.r, G = p.g, B = p.b;
      for (var k = 0; k < this.ops.length; k++) {
        var o = this.ops[k], f, t;
        switch (o.name) {
          case 'alphafade': f = num(o.fadeintime, 0.5); t = num(o.fadeouttime, 0.5); if (u < f) a *= u / f; else if (u > t) a *= 1 - (u - t) / (1 - t || 1); break;
          case 'alphachange': a *= ramp(o, u, num(o.startvalue, 1), num(o.endvalue, 0)); break;
          case 'sizechange': s *= ramp(o, u, num(o.startvalue, 1), num(o.endvalue, 0)); break;
          case 'colorchange': var A = vec(o.startvalue, '1 1 1'), Z = vec(o.endvalue, '1 1 1'); R *= ramp(o, u, A[0], Z[0]); G *= ramp(o, u, A[1], Z[1]); B *= ramp(o, u, A[2], Z[2]); break;
          case 'oscillatealpha': a *= wave(o, p, 0, 10, 0, 1); break;
          case 'oscillatesize': s *= wave(o, p, 0, 10, 0.8, 1.2); break;
          case 'oscillateposition': var m = o.m || (o.m = vec(o.mask, '1 1 0')); f = num(o.frequencymin, 0) + (num(o.frequencymax, 5) - num(o.frequencymin, 0)) * p.s2; t = (num(o.scalemin, 0) + (num(o.scalemax, 1) - num(o.scalemin, 0)) * p.s) * Math.sin(p.age * f + p.s3 * 6.283); x += t * m[0]; y += t * m[1]; break;
        }
      }
      r.x = x; r.y = y; r.s = s; r.a = a; r.r = R; r.g = G; r.b = B; r.u = u;
    },
    fill: function (out, n, dx, dy) {
      var r = {}, t = this.tex, fr = t.frames, ratio = t.ih / t.iw || 1, mode = this.def.animationmode, seq = num(this.def.sequencemultiplier, 1) || 1, cap = out.length / 16 | 0;
      for (var i = 0; i < this.list.length && n < cap; i++) {
        var p = this.list[i]; this.look(p, r);
        if (r.a <= 0.002) continue;
        var o = n++ * 16, w = r.s, h = r.s * ratio, rot = p.rot, x = r.x, y = r.y;
        if (/trail/.test(this.renderer)) {
          var sp = Math.hypot(p.vx, p.vy), len = this.renderer === 'ropetrail' ? sp * Math.min(this.trail, p.age) : Math.min(sp * this.trail, this.trailMax * r.s);
          h = Math.max(w, len); rot = Math.atan2(p.vy, p.vx) - Math.PI / 2;
          if (this.renderer === 'ropetrail' && sp) { x -= p.vx / sp * h / 2; y -= p.vy / sp * h / 2; }
        }
        out[o] = x + dx; out[o + 1] = y + dy; out[o + 2] = w; out[o + 3] = h; out[o + 4] = Math.cos(rot); out[o + 5] = Math.sin(rot); out[o + 6] = 0; out[o + 7] = 0;
        out[o + 8] = r.r; out[o + 9] = r.g; out[o + 10] = r.b; out[o + 11] = r.a;
        if (fr) { var f = fr[mode === 'randomframe' ? p.frame * fr.length | 0 : (r.u * seq * fr.length | 0) % fr.length]; out[o + 12] = f.x; out[o + 13] = f.y; out[o + 14] = f.ax || f.bx; out[o + 15] = f.by || f.ay; }
        else { out[o + 12] = 0; out[o + 13] = 0; out[o + 14] = t.iw / t.w; out[o + 15] = t.ih / t.h; }
      }
      return n;
    },
    draw: function (matrix, alpha) {
      if (!partProg) { partProg = link(VPART, FPART); }
      if (!this.vao) {
        this.vao = gl.createVertexArray(); gl.bindVertexArray(this.vao);
        gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer()); gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-0.5, 0.5, 0.5, 0.5, -0.5, -0.5, 0.5, -0.5]), gl.STATIC_DRAW);
        gl.enableVertexAttribArray(0); gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 8, 0);
        this.vbo = gl.createBuffer(); gl.bindBuffer(gl.ARRAY_BUFFER, this.vbo);
        for (var i = 0; i < 4; i++) { gl.enableVertexAttribArray(1 + i); gl.vertexAttribPointer(1 + i, 4, gl.FLOAT, false, 64, i * 16); gl.vertexAttribDivisor(1 + i, 1); }
      }
      this.batch([[this, 0, 0]], matrix, alpha);
      var self = this, groups = {};
      this.children.forEach(function (c) { c.draw(matrix, alpha); });
      this.live.forEach(function (c) { (groups[c.def.material] = groups[c.def.material] || []).push([c, c.at.x, c.at.y]); });
      for (var g in groups) this.batch(groups[g], matrix, alpha);
    },
    batch: function (systems, matrix, alpha) {
      var total = 0; systems.forEach(function (s) { total += s[0].list.length; });
      if (!total) return;
      if (!this.buf || this.buf.length < total * 16) this.buf = new Float32Array(Math.max(64, total * 2) * 16);
      var n = 0, b = this.buf, t = systems[0][0]; systems.forEach(function (s) { n = s[0].fill(b, n, s[1], s[2]); });
      if (!n) return;
      if (alpha !== 1) for (var i = 0; i < n; i++) b[i * 16 + 11] *= alpha;
      gl.bindVertexArray(this.vao); gl.bindBuffer(gl.ARRAY_BUFFER, this.vbo); gl.bufferData(gl.ARRAY_BUFFER, b.subarray(0, n * 16), gl.DYNAMIC_DRAW);
      gl.useProgram(partProg.p); gl.uniformMatrix4fv(partProg.u.m.loc, false, matrix); gl.uniform1f(partProg.u.gain.loc, t.gain); gl.uniform1i(partProg.u.fmt.loc, t.tex.format || 0);
      gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, t.tex.tex); gl.uniform1i(partProg.u.a.loc, 0);
      blend(t.additive ? 'additive' : 'translucent');
      gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, 4, n);
    }
  };
  function ramp(o, u, a, b) { var s = num(o.starttime, 0), e = num(o.endtime, 1); return u <= s ? a : u >= e ? b : a + (b - a) * (u - s) / (e - s || 1); }
  function wave(o, p, fa, fb, sa, sb) { var f = num(o.frequencymin, fa) + (num(o.frequencymax, fb) - num(o.frequencymin, fa)) * p.s, lo = num(o.scalemin, sa), hi = num(o.scalemax, sb), ph = num(o.phasemin) + (num(o.phasemax, 6.283) - num(o.phasemin)) * p.s3; return lo + (hi - lo) * (Math.cos(p.age * f + ph) * 0.5 + 0.5); }
  function flow(x, y) { return Math.sin(x * 1.7 + Math.sin(y * 1.3) * 1.9 + y * 0.6) * 0.6 + Math.sin(y * 2.3 - x * 0.9 + Math.sin(x * 2.1)) * 0.4; }

  // ================================================================== Dessin

  function liveEffects(l) { return l.effects.filter(function (e) { return e.visible.value; }); }
  function isLive(fx) { return fx.passes.some(function (p) { return p.prog && (p.prog.live || p.set.some(function (s) { return s.prop && s.prop.track; }) || p.textures.some(function (t) { return /^_rt_(image|full)/i.test(t.name) || t.name !== 'previous' && texture(t.name) && texture(t.name).video; })); }); }

  function rt(l, key, w, h) { var t = l.rts[key]; w = Math.max(1, Math.min(MAX, Math.round(w))); h = Math.max(1, Math.min(MAX, Math.round(h))); if (t && t.pw === w && t.ph === h) return t; free(t); l.built = null; return l.rts[key] = target(w, h); }

  /** Image du calque une fois tous ses effets appliqués. */
  function render(l, matrix) {
    if (l.ready === clock.frame && l.result) return l.result;
    l.ready = clock.frame;
    var k = scaleOf(matrix), fx = liveEffects(l), changed = false, src = null;
    if (l.isText) { changed = drawText(l, k * quality); src = l.base; if (!src) return null; if (l.shift) matrix = l.matrix = mul4(matrix, trs([l.shift[0], l.shift[1], 0], [0, 0, 0], [1, 1, 1])); }
    else if (l.passthrough) changed = true;
    else if (l.tex && l.tex.video) { changed = true; src = l.tex; }
    else if (l.texName && l.texName[0] === '_') { var ref = named(l.texName); src = ref || texture('util/black'); changed = true; }
    else src = l.tex;
    if (!src && !l.passthrough) return null;
    if (l.passthrough && !fx.length && l.blending !== 'additive') return null;
    var sprite = l.sprite ? l.sprite.frame() : null;
    if (sprite && sprite !== l.lastFrame) { changed = true; l.lastFrame = sprite; }
    var plain = !sprite && src && src.iw >= src.w && src.ih >= src.h && !l.isText;
    if (!fx.length && !l.passthrough) { l.result = { tex: sprite ? l.tex.pages[sprite.page] || l.tex.tex : src.tex, uv: sprite ? [sprite.x, sprite.y, 0, 0] : null, uv2: sprite ? [sprite.ax, sprite.ay, sprite.bx, sprite.by] : plain || l.isText ? null : [src.iw / src.w, 0, 0, src.ih / src.h], mask: l.isText && l.alphaOnly, w: l.w, h: l.h, iw: l.w, ih: l.h, effected: false }; return l.result; }

    // Inutile de calculer plus de points que l'écran n'en montre.
    var nw = plain ? Math.max(l.w, src.iw) : l.w, nh = plain ? Math.max(l.h, src.ih) : l.h;
    var rw = Math.max(2, Math.min(nw, Math.ceil(l.w * k * quality))), rh = Math.max(2, Math.min(nh, Math.ceil(l.h * k * quality)));
    if (l.isText) { rw = src.pw; rh = src.ph; }
    if (l.fullscreen) { rw = canvas.width * quality; rh = canvas.height * quality; }
    var cur = plain ? src : null;
    gl.disable(gl.BLEND);
    if (!cur) {
      cur = rt(l, 'base', rw, rh); cur.w = cur.iw = l.w; cur.h = cur.ih = l.h;
      var sig = l.isText ? l.p.color.value + '|' + l.p.brightness.value : '';
      if (changed || !l.built || l.sig !== sig) {
        changed = true; l.sig = sig;
        var id = new Float32Array([2 / l.w, 0, 0, 0, 0, -2 / l.h, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);
        if (l.passthrough) { var b = grab(); passCopy(b, cur, mul4(ortho, matrix), l); }
        else {
          gl.bindFramebuffer(gl.FRAMEBUFFER, cur.fb); gl.viewport(0, 0, cur.pw, cur.ph);
          var c = l.p.color.value, br = l.p.brightness.value;
          drawTexture(finalProgram(0), sprite ? l.tex.pages[sprite.page] || l.tex.tex : src.tex, id, l.quad, { uv: sprite ? [sprite.x, sprite.y, 0, 0] : null, uv2: sprite ? [sprite.ax, sprite.ay, sprite.bx, sprite.by] : l.isText ? null : [src.iw / src.w, 0, 0, src.ih / src.h], mask: l.isText && l.alphaOnly, color: l.isText && l.alphaOnly ? [c.x * br, c.y * br, c.z * br, 1] : null });
        }
      }
    }
    // Les premiers effets immobiles sont calculés une seule fois, puis gardés.
    var still = 0; while (still < fx.length && !isLive(fx[still])) still++;
    var stamp = fx.slice(0, still).map(function (e) { return e.passes.map(function (p) { return (p.set || []).map(function (s) { return s.prop ? String(s.prop.value) : ''; }).join(); }).join(); }).join('|') + rw + 'x' + rh + fx.length;
    var start = 0;
    if (still && !changed && l.built === stamp && l.kept) { cur = l.kept; start = still; }
    for (var i = start; i < fx.length; i++) {
      cur = runEffect(l, fx[i], cur, rw, rh);
      if (i === still - 1) {
        var keep = rt(l, 'keep', rw, rh); keep.w = cur.w; keep.h = cur.h; keep.iw = cur.iw; keep.ih = cur.ih;
        if (cur !== keep && cur.fb) { gl.bindFramebuffer(gl.READ_FRAMEBUFFER, cur.fb); gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, keep.fb); gl.blitFramebuffer(0, 0, cur.pw, cur.ph, 0, 0, keep.pw, keep.ph, gl.COLOR_BUFFER_BIT, gl.NEAREST); cur = keep; }
        l.kept = cur;
      }
    }
    l.built = stamp;
    l.result = { tex: cur.tex, uv: null, uv2: null, mask: false, w: cur.w, h: cur.h, iw: cur.iw, ih: cur.ih, effected: true };
    return l.result;
  }

  var copyProg = null;
  function passCopy(from, to, m, l) { // morceau d'écran situé derrière le calque
    if (!copyProg) copyProg = link('#version 300 es\nprecision highp float;in vec3 a_Position;in vec2 a_TexCoord;uniform mat4 m;out vec2 s;void main(){gl_Position=vec4(a_TexCoord*2.0-1.0,0.0,1.0);s=(m*vec4(a_Position.xy,0.0,1.0)).xy*0.5+0.5;}', '#version 300 es\nprecision highp float;in vec2 s;uniform sampler2D a;out vec4 o;void main(){o=vec4(texture(a,s).rgb,1.0);}');
    gl.bindFramebuffer(gl.FRAMEBUFFER, to.fb); gl.viewport(0, 0, to.pw, to.ph); gl.disable(gl.BLEND);
    gl.useProgram(copyProg.p); gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, from.tex); gl.uniform1i(copyProg.u.a.loc, 0); gl.uniformMatrix4fv(copyProg.u.m.loc, false, m);
    drawMesh(l.quad);
  }

  function named(n) {
    var m = /^_rt_imageLayerComposite_(\w+?)_[ab]$/i.exec(n);
    if (m) { var l = byId[m[1]]; return l && l.def.image !== undefined || l && l.isText ? render(l, placed(l)) : null; }
    if (/^_rt_FullFrameBuffer$/i.test(n)) return grab();
    return null;
  }

  function runEffect(l, e, cur, rw, rh) {
    var bufs = {}, last = cur;
    e.fbos.forEach(function (f) { var t = rt(l, (e.key || (e.key = 'fx' + Math.random())) + f.name, rw / f.scale, rh / f.scale); t.w = t.iw = cur.iw / f.scale; t.h = t.ih = cur.ih / f.scale; bufs[f.name] = t; });
    function get(n, slot) {
      if (n === 'previous') return last;
      if (bufs[n]) return bufs[n];
      if (n[0] === '_') return named(n) || texture('util/black');
      return texture(n) || texture(slot ? 'util/white' : 'util/black');
    }
    e.passes.forEach(function (p) {
      var out;
      if (p.command) {
        var a = bufs[p.source] || last, z = bufs[p.target];
        if (p.command === 'swap' && bufs[p.source] && z) { bufs[p.source] = z; bufs[p.target] = a; }
        else if (z && a.fb) { gl.bindFramebuffer(gl.READ_FRAMEBUFFER, a.fb); gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, z.fb); gl.blitFramebuffer(0, 0, a.pw, a.ph, 0, 0, z.pw, z.ph, gl.COLOR_BUFFER_BIT, gl.LINEAR); }
        return;
      }
      var bound = {}; p.textures.forEach(function (t) { bound[t.slot] = get(t.name, t.slot); });
      if (p.target && bufs[p.target]) out = bufs[p.target];
      else { out = rt(l, 'a', rw, rh); if (out === last || out === cur) { out = rt(l, 'b', rw, rh); if (out === last) out = rt(l, 'a', rw, rh); } out.w = cur.iw; out.h = cur.ih; out.iw = cur.iw; out.ih = cur.ih; }
      gl.disable(gl.BLEND);
      gl.bindFramebuffer(gl.FRAMEBUFFER, out.fb); gl.viewport(0, 0, out.pw, out.ph);
      gl.clearColor(0, 0, 0, 0); gl.clear(gl.COLOR_BUFFER_BIT);
      gl.useProgram(p.prog.gl.p);
      p.textures.forEach(function (t) { gl.activeTexture(gl.TEXTURE0 + t.slot); gl.bindTexture(gl.TEXTURE_2D, bound[t.slot].tex); gl.uniform1i(t.loc, t.slot); });
      var ctx = { bound: bound, w: out.w, h: out.h, mvp: new Float32Array([2 / l.w, 0, 0, 0, 0, -2 / l.h, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]) };
      p.set.forEach(function (s) { if (s.prop) uniform(s.u, s.type, s.prop.value); else system(s.u, s.name, ctx); });
      drawMesh(p.prog.raw ? full : l.quad);
      if (!p.target || !bufs[p.target]) last = out;
    });
    return last;
  }

  function drawLayer(l) {
    if (l.group || l.empty || !shown(l)) return;
    var alpha = l.p.alpha.value, m = placed(l);
    if (alpha <= 0.001) return;
    if (l.particles) { gl.bindFramebuffer(gl.FRAMEBUFFER, null); gl.viewport(0, 0, canvas.width, canvas.height); l.particles.draw(mul4(ortho, m), alpha); return; }
    l.matrix = m;
    var r = render(l, m);
    if (!r) return;
    m = l.matrix;
    var c = l.p.color.value, b = l.p.brightness.value, baked = l.isText && (r.effected || !l.alphaOnly), color = baked ? [1, 1, 1, alpha] : [c.x * b, c.y * b, c.z * b, alpha];
    var opaque = l.blending === 'normal' && !r.effected && !l.puppet, behind = l.blendMode ? grab().tex : null;
    gl.bindFramebuffer(gl.FRAMEBUFFER, null); gl.viewport(0, 0, canvas.width, canvas.height);
    blend(l.blendMode ? 'none' : l.blending === 'additive' ? 'additive' : 'translucent');
    drawTexture(finalProgram(l.blendMode), r.tex, mul4(ortho, m), l.puppet ? l.puppet.mesh : l.quad, { uv: r.uv, uv2: r.uv2, mask: r.mask, color: color, opaque: opaque, behind: behind });
  }

  // ------------------------------------------------------------------ Galet lumineux général de la scène

  var bloomRT = [], bloom = null;
  function drawBloom() {
    if (!glow) glow = {
      pick: link(VFIN, '#version 300 es\nprecision highp float;in vec2 t;in vec2 s;uniform sampler2D a;uniform vec4 color;out vec4 o;void main(){vec2 d=1.0/vec2(textureSize(a,0));vec3 c=(texture(a,t+d*vec2(-1,-1)).rgb+texture(a,t+d*vec2(1,-1)).rgb+texture(a,t+d*vec2(-1,1)).rgb+texture(a,t+d).rgb)*0.25;float l=max(c.r,max(c.g,c.b));o=vec4(c*clamp(l-color.x,0.0,1.0)*color.y,1.0);}'),
      blur: link(VFIN, '#version 300 es\nprecision highp float;in vec2 t;in vec2 s;uniform sampler2D a;uniform vec4 color;out vec4 o;void main(){vec2 d=color.xy/vec2(textureSize(a,0));vec4 c=texture(a,t)*0.1976;c+=(texture(a,t+d*1.4092)+texture(a,t-d*1.4092))*0.296;c+=(texture(a,t+d*3.2979)+texture(a,t-d*3.2979))*0.0935;c+=(texture(a,t+d*5.2063)+texture(a,t-d*5.2063))*0.0117;o=c;}')
    };
    var w = canvas.width / 4 | 0, h = canvas.height / 4 | 0;
    if (!bloomRT.length || bloomRT[0].pw !== w || bloomRT[0].ph !== h) { bloomRT.forEach(free); bloomRT = [target(w, h), target(w, h)]; }
    var src = grab(), id = identity();
    gl.disable(gl.BLEND); gl.viewport(0, 0, w, h);
    gl.bindFramebuffer(gl.FRAMEBUFFER, bloomRT[0].fb); drawTexture(glow.pick, src.tex, id, full, { color: [bloom.threshold, bloom.strength, 0, 0] });
    for (var i = 0; i < 2; i++) {
      gl.bindFramebuffer(gl.FRAMEBUFFER, bloomRT[1].fb); drawTexture(glow.blur, bloomRT[0].tex, id, full, { color: [1 + i, 0, 0, 0] });
      gl.bindFramebuffer(gl.FRAMEBUFFER, bloomRT[0].fb); drawTexture(glow.blur, bloomRT[1].tex, id, full, { color: [0, 1 + i, 0, 0] });
    }
    gl.bindFramebuffer(gl.FRAMEBUFFER, null); gl.viewport(0, 0, canvas.width, canvas.height);
    blend('additive'); drawTexture(finalProgram(0), bloomRT[0].tex, id, full, { opaque: true });
  }

  // ================================================================== Place sur l'écran, souris, musique

  var wanted = null;
  function layout() {
    var r = window.devicePixelRatio || 1, w = Math.max(1, Math.round(innerWidth * r)), h = Math.max(1, Math.round(innerHeight * r));
    if (canvas.width !== w || canvas.height !== h) { canvas.width = w; canvas.height = h; }
    var c = wanted || { x: 0.5, y: 0.5, z: 1 }, k = Math.max(w / W, h / H) * c.z; // même calcul que WallCrop.Place
    view = { x: (w - W * k) * c.x, y: (h - H * k) * c.y, w: W * k, h: H * k };
    pixels = view.w / W;
    var a = 2 * view.w / W / w, b = 2 * view.h / H / h;
    ortho = new Float32Array([a, 0, 0, 0, 0, b, 0, 0, 0, 0, 1, 0, 2 * view.x / w - 1, 1 - 2 * (view.y + view.h) / h, 0, 1]);
    touch();
  }
  /** Cadrage choisi dans Galet : position de 0 à 1 et zoom (null : remplir, centré). */
  window.galetPlace = function (p) { wanted = p; if (scene) layout(); };
  addEventListener('resize', function () { if (scene) layout(); });

  function hit(l, p) {
    if (!l.w || !shown(l) || l.group) return false;
    var v = inv4(l.world || worldOf(l, 0)), x = v[0] * p[0] + v[4] * p[1] + v[12], y = v[1] * p[0] + v[5] * p[1] + v[13];
    return Math.abs(x) <= l.w / 2 && Math.abs(y) <= l.h / 2;
  }
  function cursor(type, ev) {
    mouse.x = ev.clientX / innerWidth; mouse.y = ev.clientY / innerHeight; mouse.seen = true;
    if (!scene) return;
    var p = worldMouse(), e = { worldPosition: new Vec3(p[0], p[1], 0), button: 0, x: p[0], y: p[1] };
    scripted.forEach(function (s) {
      var l = s.owner && (s.owner.layer || s.owner); if (!l || !s.run) return;
      if (!(s.run.cursorEnter || s.run.cursorLeave || s.run.cursorDown || s.run.cursorUp || s.run.cursorMove || s.run.cursorClick)) return;
      var v = inv4(l.world || identity()); e.localPosition = new Vec3(v[0] * p[0] + v[4] * p[1] + v[12], v[1] * p[0] + v[5] * p[1] + v[13], 0);
      var over = hit(l, p);
      if (over !== !!s.over) { s.over = over; fire(s, over ? 'cursorEnter' : 'cursorLeave', e); }
      if (type === 'move') fire(s, 'cursorMove', e);
      if (type === 'down' && over) { s.pressed = true; fire(s, 'cursorDown', e); }
      if (type === 'up' && (over || s.pressed)) { fire(s, 'cursorUp', e); if (over && s.pressed) fire(s, 'cursorClick', e); s.pressed = false; }
    });
    if (type !== 'move') touch();
  }
  addEventListener('mousemove', function (e) { cursor('move', e); });
  addEventListener('mousedown', function (e) { mouse.down = true; cursor('down', e); });
  addEventListener('mouseup', function (e) { mouse.down = false; cursor('up', e); });

  // Galet donne le morceau en cours toutes les deux secondes.
  var song = null;
  window.livelySystemInformation = function () { };
  window.livelyCurrentTrack = function (t) {
    if (!scene) return;
    var k = t ? t.Title + '|' + t.Artist : '';
    if (k === song) return;
    song = k;
    broadcast('mediaStatusChanged', { enabled: !!t });
    if (t) broadcast('mediaPropertiesChanged', { title: t.Title, artist: t.Artist, albumTitle: '', albumArtist: t.Artist, subTitle: '', genres: '', contentType: 'music' });
    broadcast('mediaPlaybackChanged', { state: t ? MediaPlaybackEvent.PLAYBACK_PLAYING : MediaPlaybackEvent.PLAYBACK_STOPPED });
  };

  // ================================================================== Boucle

  var lastTime = 0, skipped = 0, every = 1, deltas = [], slow = 0, textTick = 0;
  function alive() { // quelque chose bouge-t-il tout seul ?
    for (var i = 0; i < layers.length; i++) {
      var l = layers[i]; if (l.empty || l.group || !shown(l)) continue;
      if (l.particles || l.tex && l.tex.video || l.puppet && l.puppet.layers.length) return true;
      if (l.p.alpha.value > 0.001 && liveEffects(l).some(isLive)) return true;
    }
    return false;
  }
  function tick(now) {
    requestAnimationFrame(tick);
    if (document.hidden) return;
    // Cadence : un rafraîchissement sur deux au-delà de 75 images par seconde (régulier, deux fois moins de travail).
    if (lastRaf) { deltas.push(now - lastRaf); if (deltas.length > 90) measure(); }
    lastRaf = now;
    if (++skipped < every) return;
    skipped = 0;
    var dt = Math.min(0.1, Math.max(0, (now - lastTime) / 1000)); lastTime = now;
    var begin = performance.now();
    advance(dt);
    if (moving || dirty) { draw(); drawn++; }
    spent += performance.now() - begin;
  }
  var lastRaf = 0, best = 1000;
  window.galetRested = function (r) { // écran caché : les vidéos de la scène s'arrêtent aussi
    lastRaf = 0; lastTime = performance.now();
    layers.forEach(function (l) { var v = l.tex && l.tex.video; if (!v) return; if (r) { if (!v.paused) { v.galetHeld = true; v.pause(); } } else if (v.galetHeld) { v.galetHeld = false; v.play(); } });
  };
  function measure() {
    deltas.sort(function (a, b) { return a - b; });
    var mid = deltas[deltas.length >> 1], high = deltas[Math.floor(deltas.length * 0.8)]; deltas = [];
    best = Math.min(best, mid);
    var rate = 1000 / best, n = Math.max(1, Math.ceil(rate / 76));
    if (n > every) every = n;
    // La carte graphique ne suit pas : moins d'images, puis moins de détails.
    if (high > best * 1.8) { if (++slow >= 3) { slow = 0; if (rate / every > 40) every++; else if (quality > 0.55) { quality *= 0.8; layers.forEach(function (l) { l.built = null; }); } } } else slow = 0;
  }
  function advance(dt) {
    clock.frame++; clock.dt = dt; clock.t += dt;
    var d = new Date(); engine.frametime = dt; engine.runtime = clock.t; engine.timeOfDay = (d.getHours() * 3600 + d.getMinutes() * 60 + d.getSeconds()) / 86400;
    tracks.forEach(function (p) { if (p.track) { p.track.step(dt); p.set(p.track.value()); } });
    textTick += dt; var texts = textTick >= 0.2; if (texts) textTick = 0;
    for (var i = 0; i < scripted.length; i++) { var s = scripted[i]; if (s.run && s.run.update && (s.timed || texts || s.fast)) take(s, fire(s, 'update', give(s))); }
    if (parallax.on || mouse.seen) {
      var f = parallax.delay > 0 ? 1 - Math.exp(-dt / Math.max(0.02, parallax.delay)) : 1, ox = mouse.sx, oy = mouse.sy;
      mouse.sx += (mouse.x - mouse.sx) * f; mouse.sy += (mouse.y - mouse.sy) * f;
      if (parallax.on && Math.abs(ox - mouse.sx) + Math.abs(oy - mouse.sy) > 0.00002) touch();
    }
    for (i = 0; i < layers.length; i++) {
      var l = layers[i]; if (!shown(l)) continue;
      if (l.sprite) l.sprite.step(dt);
      if (l.particles) { worldOf(l, 0); l.particles.step(dt); }
      if (l.puppet) movePuppet(l.puppet, dt);
      if (l.tex && l.tex.video && l.tex.video.readyState >= 2) { gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, l.tex.tex); gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, l.tex.video); }
    }
    moving = alive();
    mouse.lx = mouse.x; mouse.ly = mouse.y;
  }
  var clear = [0, 0, 0];
  function draw() {
    dirty = false;
    gl.bindFramebuffer(gl.FRAMEBUFFER, null); gl.viewport(0, 0, canvas.width, canvas.height);
    gl.clearColor(clear[0], clear[1], clear[2], 1); gl.clear(gl.COLOR_BUFFER_BIT);
    layers.slice().forEach(function (l) { try { drawLayer(l); } catch (e) { note('Dessin « ' + l.name + ' » : ' + e.message); l.empty = true; } });
    if (bloom) drawBloom();
  }
  window.galetStep = function (seconds) { for (var t = 0; t < seconds; t += 1 / 30) advance(1 / 30); draw(); gl.finish(); }; // pour les essais

  var drawn = 0, spent = 0;
  window.galetStats = function () { return { images: drawn, temps: +(spent / Math.max(1, drawn)).toFixed(2), un_sur: every, qualite: quality, ecran: +best.toFixed(2), secondes: +clock.t.toFixed(1) }; };

  // ================================================================== Démarrage

  async function start() {
    var got = await Promise.all([fetch('scene.pkg').then(function (r) { if (!r.ok) throw new Error('scène introuvable'); return r.arrayBuffer(); }), fetch('project.json').then(function (r) { return r.ok ? r.text() : '{}'; }).catch(function () { return '{}'; })]);
    readPackage(got[0]);
    var project = {}; try { project = JSON.parse(got[1].replace(/^﻿/, '')); } catch (e) { }
    var props = project.general && project.general.properties || {};
    for (var k in props) if (props[k] && props[k].value !== undefined) { user[k] = props[k].value; engine.userProperties[k] = parse(props[k].value); }
    var def = jsonFile(project.file && file(project.file) ? project.file : 'scene.json');
    if (!def) throw new Error('description de scène absente');
    general = def.general || {};
    var o = general.orthogonalprojection;
    if (o && num(o.width) >= 16 && num(o.height) >= 16) { W = num(o.width); H = num(o.height); }

    // Textures et polices d'abord : la suite est immédiate.
    for (var f in files) {
      var m = /^materials\/(.+)\.tex$/.exec(f);
      if (m) try { textures[m[1]] = await loadTexture(m[1]); } catch (e) { note('Texture « ' + m[1] + ' » : ' + e.message); textures[m[1]] = null; delete textures[m[1]]; }
      if (/\.(ttf|otf|woff2?)$/.test(f)) try { var ff = new FontFace('police' + Object.keys(fonts).length, files[f].slice().buffer); await ff.load(); document.fonts.add(ff); fonts[f] = ff.family; } catch (e) { note('Police « ' + f + ' » : ' + e.message); }
    }
    if (!(o && num(o.width) >= 16)) { var first = (def.objects || []).filter(function (x) { return x.image; })[0], im = first && jsonFile(first.image), mt = im && im.material && jsonFile(im.material), tx = mt && mt.passes && mt.passes[0].textures && texture(mt.passes[0].textures[0]); if (tx) { W = tx.iw; H = tx.ih; } }

    function G(n, d) { return new Prop(general[n], d).value; }
    clear = G('clearcolor', new Vec3(0)).toArray();
    parallax = { on: G('cameraparallax', false), amount: G('cameraparallaxamount', 0.5), influence: G('cameraparallaxmouseinfluence', 0.5), delay: G('cameraparallaxdelay', 0.1) };
    if (!parallax.amount) parallax.on = false;
    if (G('bloom', false)) bloom = { strength: G('bloomstrength', 2), threshold: G('bloomthreshold', 0.65) };
    engine.screenResolution = new Vec2(innerWidth, innerHeight); engine.canvasSize = new Vec2(W, H);

    scene = def; layout();
    (def.objects || []).forEach(function (x) { if (!x) return; try { var l = build(x); if (l) layers.push(l); } catch (e) { note('Élément « ' + x.name + ' » : ' + e.message); } });
    layers.forEach(function (l) { if (l.def.parent !== undefined && byId[l.def.parent] && byId[l.def.parent] !== l) l.parent = byId[l.def.parent]; });
    if (!layers.some(function (l) { return !l.group && !l.empty; })) throw new Error('rien à afficher dans cette scène');

    var list = scripted.slice();
    list.forEach(startScript);
    list.forEach(function (s) { s.fast = s.label === 'text' && /frametime|registerAudio|getMilliseconds/.test(s.source); if (s.run && s.run.init) take(s, fire(s, 'init', give(s))); });
    broadcast('applyUserProperties', engine.userProperties);
    window.livelyCurrentTrack(null);
    textTick = 1; // les textes sont calculés dès la première image
    advance(0.016); draw();
    lastTime = performance.now();
    requestAnimationFrame(tick);
    window.galetReady = true;
  }
  start().catch(function (e) { window.galetError = e && e.message || String(e); window.galetReady = true; });
})();
