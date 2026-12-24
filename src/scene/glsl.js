// Traduit les effets (.vert / .frag) livrés avec les scènes vers le langage du navigateur (GLSL ES 3.00).
// Ces effets sont écrits dans un dialecte tolérant : entiers mélangés aux décimaux, vecteurs tronqués en silence,
// macros inconnues valant 0… Le navigateur refuse tout cela : chaque expression est donc relue, typée, puis réécrite.
'use strict';
var SceneGLSL = (function () {

  // ------------------------------------------------------------------ Fichiers communs (fonctions attendues par les effets)
  var INC = {};
  INC['common.h'] = `
#define M_PI 3.14159265359
#define M_PI_HALF 1.57079632679
#define M_PI_2 6.28318530718
#define SQRT_2 1.41421356237
#define SQRT_3 1.73205080756
vec3 hsv2rgb(vec3 c) {
  vec4 K = vec4(1.0, 2.0 / 3.0, 1.0 / 3.0, 3.0);
  vec3 p = abs(fract(c.xxx + K.xyz) * 6.0 - K.www);
  return c.z * mix(K.xxx, clamp(p - K.xxx, 0.0, 1.0), c.y);
}
vec3 rgb2hsv(vec3 c) {
  vec4 K = vec4(0.0, -1.0 / 3.0, 2.0 / 3.0, -1.0);
  vec4 p = mix(vec4(c.bg, K.wz), vec4(c.gb, K.xy), step(c.b, c.g));
  vec4 q = mix(vec4(p.xyw, c.r), vec4(c.r, p.yzx), step(p.x, c.r));
  float d = q.x - min(q.w, q.y);
  float e = 1.0e-10;
  return vec3(abs(q.z + (q.w - q.y) / (6.0 * d + e)), d / (q.x + e), q.x);
}
vec2 rotateVec2(vec2 v, float r) {
  vec2 cs = vec2(cos(r), sin(r));
  return vec2(v.x * cs.x - v.y * cs.y, v.x * cs.y + v.y * cs.x);
}
float greyscale(vec3 color) { return dot(color, vec3(0.11, 0.59, 0.3)); }
`;
  INC['common_perspective.h'] = `
mat3 squareToQuad(vec2 p0, vec2 p1, vec2 p2, vec2 p3) {
  float dx0 = p0.x, dy0 = p0.y, dx1 = p1.x, dy1 = p1.y, dx2 = p2.x, dy2 = p2.y, dx3 = p3.x, dy3 = p3.y;
  float sx = dx0 - dx1 + dx2 - dx3;
  float sy = dy0 - dy1 + dy2 - dy3;
  float a1 = dx1 - dx2, a2 = dx3 - dx2, b1 = dy1 - dy2, b2 = dy3 - dy2;
  float den = a1 * b2 - b1 * a2;
  den = abs(den) < 0.0000001 ? 0.0000001 : den;
  float g = (sx * b2 - sy * a2) / den;
  float h = (a1 * sy - b1 * sx) / den;
  return mat3(dx1 - dx0 + g * dx1, dy1 - dy0 + g * dy1, g,
              dx3 - dx0 + h * dx3, dy3 - dy0 + h * dy3, h,
              dx0, dy0, 1.0);
}
`;
  INC['common_blur.h'] = `
vec4 blur13a(vec2 u, vec2 d) {
  vec2 o1 = 1.4091998770852122 * d, o2 = 3.2979348079914822 * d, o3 = 5.2062900776825969 * d;
  return texSample2D(g_Texture0, u) * 0.1976406528809576
    + texSample2D(g_Texture0, u + o1) * 0.2959855056006557 + texSample2D(g_Texture0, u - o1) * 0.2959855056006557
    + texSample2D(g_Texture0, u + o2) * 0.0935333619980593 + texSample2D(g_Texture0, u - o2) * 0.0935333619980593
    + texSample2D(g_Texture0, u + o3) * 0.0116608059608062 + texSample2D(g_Texture0, u - o3) * 0.0116608059608062;
}
vec4 blur7a(vec2 u, vec2 d) {
  vec2 o1 = 2.3515644035337887 * d, o2 = 0.469433779698372 * d, o3 = 1.4091998770852121 * d, o4 = 3.0 * d;
  return texSample2D(g_Texture0, u + o1) * 0.2028175528299753 + texSample2D(g_Texture0, u + o2) * 0.4044856614512112
    + texSample2D(g_Texture0, u - o3) * 0.3213933537319605 + texSample2D(g_Texture0, u - o4) * 0.0713034319868530;
}
vec4 blur3a(vec2 u, vec2 d) {
  return texSample2D(g_Texture0, u + d) * 0.25 + texSample2D(g_Texture0, u) * 0.5 + texSample2D(g_Texture0, u - d) * 0.25;
}
vec3 blur13(vec2 u, vec2 d) { return blur13a(u, d).rgb; }
vec3 blur7(vec2 u, vec2 d) { return blur7a(u, d).rgb; }
vec3 blur3(vec2 u, vec2 d) { return blur3a(u, d).rgb; }
vec2 rotateTurn(vec2 v, float r) { return vec2(v.x * cos(r) - v.y * sin(r), v.x * sin(r) + v.y * cos(r)); }
vec4 blurRadial13a(vec2 u, vec2 center, float amt) {
  vec2 d = u - center; float a = amt * 0.01;
  return texSample2D(g_Texture0, center + rotateTurn(d, a * 0.0)) * 0.1976406528809576 + texSample2D(g_Texture0, center + rotateTurn(d, a * 1.4091998770852122)) * 0.2959855056006557 + texSample2D(g_Texture0, center + rotateTurn(d, a * (-1.4091998770852122))) * 0.2959855056006557 + texSample2D(g_Texture0, center + rotateTurn(d, a * 3.2979348079914822)) * 0.0935333619980593 + texSample2D(g_Texture0, center + rotateTurn(d, a * (-3.2979348079914822))) * 0.0935333619980593 + texSample2D(g_Texture0, center + rotateTurn(d, a * 5.2062900776825969)) * 0.0116608059608062 + texSample2D(g_Texture0, center + rotateTurn(d, a * (-5.2062900776825969))) * 0.0116608059608062;
}
vec4 blurRadial7a(vec2 u, vec2 center, float amt) {
  vec2 d = u - center; float a = amt * 0.01;
  return texSample2D(g_Texture0, center + rotateTurn(d, a * 2.3515644035337887)) * 0.2028175528299753 + texSample2D(g_Texture0, center + rotateTurn(d, a * 0.469433779698372)) * 0.4044856614512112 + texSample2D(g_Texture0, center + rotateTurn(d, a * (-1.4091998770852121))) * 0.3213933537319605 + texSample2D(g_Texture0, center + rotateTurn(d, a * (-3.0))) * 0.0713034319868530;
}
vec4 blurRadial3a(vec2 u, vec2 center, float amt) {
  vec2 d = u - center; float a = amt * 0.01;
  return texSample2D(g_Texture0, center + rotateTurn(d, a * 1.0)) * 0.25 + texSample2D(g_Texture0, center + rotateTurn(d, a * 0.0)) * 0.5 + texSample2D(g_Texture0, center + rotateTurn(d, a * (-1.0))) * 0.25;
}
`;
  INC['common_blending.h'] = `
vec3 RGBToHSL(vec3 c) {
  float a = max(c.r, max(c.g, c.b)), b = min(c.r, min(c.g, c.b)), d = a - b, l = (a + b) * 0.5, h = 0.0, s = 0.0;
  if (d > 0.00001) {
    s = l < 0.5 ? d / (a + b) : d / (2.0 - a - b);
    if (a == c.r) h = (c.g - c.b) / d / 6.0; else if (a == c.g) h = (c.b - c.r) / d / 6.0 + 1.0 / 3.0; else h = (c.r - c.g) / d / 6.0 + 2.0 / 3.0;
    if (h < 0.0) h += 1.0;
  }
  return vec3(h, s, l);
}
vec3 HSLToRGB(vec3 c) {
  vec3 k = clamp(abs(fract(vec3(c.x, c.x + 2.0 / 3.0, c.x + 1.0 / 3.0)) * 6.0 - 3.0) - 1.0, 0.0, 1.0);
  return c.z + c.y * (1.0 - abs(2.0 * c.z - 1.0)) * (k - 0.5);
}

float bl_burn(float a, float b) { return b <= 0.0 ? b : max(1.0 - (1.0 - a) / b, 0.0); }
float bl_dodge(float a, float b) { return b >= 1.0 ? b : min(a / (1.0 - b), 1.0); }
float bl_overlay(float a, float b) { return a < 0.5 ? 2.0 * a * b : 1.0 - 2.0 * (1.0 - a) * (1.0 - b); }
float bl_soft(float a, float b) { return b < 0.5 ? 2.0 * a * b + a * a * (1.0 - 2.0 * b) : sqrt(max(a, 0.0)) * (2.0 * b - 1.0) + 2.0 * a * (1.0 - b); }
float bl_vivid(float a, float b) { return b < 0.5 ? bl_burn(a, 2.0 * b) : bl_dodge(a, 2.0 * (b - 0.5)); }
float bl_linear(float a, float b) { return b < 0.5 ? max(a + 2.0 * b - 1.0, 0.0) : min(a + 2.0 * (b - 0.5), 1.0); }
float bl_pin(float a, float b) { return b < 0.5 ? min(a, 2.0 * b) : max(a, 2.0 * (b - 0.5)); }
float bl_reflect(float a, float b) { return b >= 1.0 ? b : min(a * a / (1.0 - b), 1.0); }
vec3 BlendDarken(vec3 a, vec3 b) { return min(a, b); }
vec3 BlendLighten(vec3 a, vec3 b) { return max(a, b); }
vec3 BlendMultiply(vec3 a, vec3 b) { return a * b; }
vec3 BlendScreen(vec3 a, vec3 b) { return vec3(1.0) - (vec3(1.0) - a) * (vec3(1.0) - b); }
vec3 BlendLinearDodge(vec3 a, vec3 b) { return min(a + b, vec3(1.0)); }
vec3 BlendAdd(vec3 a, vec3 b) { return min(a + b, vec3(1.0)); }
vec3 BlendSubtract(vec3 a, vec3 b) { return max(a + b - vec3(1.0), vec3(0.0)); }
vec3 BlendColorBurn(vec3 a, vec3 b) { return vec3(bl_burn(a.r, b.r), bl_burn(a.g, b.g), bl_burn(a.b, b.b)); }
vec3 BlendColorDodge(vec3 a, vec3 b) { return vec3(bl_dodge(a.r, b.r), bl_dodge(a.g, b.g), bl_dodge(a.b, b.b)); }
vec3 BlendOverlay(vec3 a, vec3 b) { return vec3(bl_overlay(a.r, b.r), bl_overlay(a.g, b.g), bl_overlay(a.b, b.b)); }
vec3 BlendHardLight(vec3 a, vec3 b) { return BlendOverlay(b, a); }
vec3 BlendSoftLight(vec3 a, vec3 b) { return vec3(bl_soft(a.r, b.r), bl_soft(a.g, b.g), bl_soft(a.b, b.b)); }
vec3 BlendVividLight(vec3 a, vec3 b) { return vec3(bl_vivid(a.r, b.r), bl_vivid(a.g, b.g), bl_vivid(a.b, b.b)); }
vec3 BlendLinearLight(vec3 a, vec3 b) { return vec3(bl_linear(a.r, b.r), bl_linear(a.g, b.g), bl_linear(a.b, b.b)); }
vec3 BlendPinLight(vec3 a, vec3 b) { return vec3(bl_pin(a.r, b.r), bl_pin(a.g, b.g), bl_pin(a.b, b.b)); }
vec3 BlendHardMix(vec3 a, vec3 b) { return step(vec3(0.5), BlendVividLight(a, b)); }
vec3 BlendDifference(vec3 a, vec3 b) { return abs(a - b); }
vec3 BlendExclusion(vec3 a, vec3 b) { return a + b - 2.0 * a * b; }
vec3 BlendReflect(vec3 a, vec3 b) { return vec3(bl_reflect(a.r, b.r), bl_reflect(a.g, b.g), bl_reflect(a.b, b.b)); }
vec3 BlendGlow(vec3 a, vec3 b) { return BlendReflect(b, a); }
vec3 BlendPhoenix(vec3 a, vec3 b) { return min(a, b) - max(a, b) + vec3(1.0); }
vec3 BlendAverage(vec3 a, vec3 b) { return (a + b) / 2.0; }
vec3 BlendNegation(vec3 a, vec3 b) { return vec3(1.0) - abs(vec3(1.0) - a - b); }
vec3 bl_toHsl(vec3 c) {
  float mn = min(min(c.r, c.g), c.b), mx = max(max(c.r, c.g), c.b), d = mx - mn;
  vec3 h = vec3(0.0, 0.0, (mx + mn) / 2.0);
  if (d > 0.00001) {
    h.y = h.z < 0.5 ? d / (mx + mn) : d / max(2.0 - mx - mn, 0.00001);
    if (mx == c.r) h.x = (c.g - c.b) / d + (c.g < c.b ? 6.0 : 0.0);
    else if (mx == c.g) h.x = (c.b - c.r) / d + 2.0;
    else h.x = (c.r - c.g) / d + 4.0;
    h.x /= 6.0;
  }
  return h;
}
vec3 bl_fromHsl(vec3 h) {
  vec3 k = clamp(abs(mod(h.x * 6.0 + vec3(0.0, 4.0, 2.0), 6.0) - 3.0) - 1.0, 0.0, 1.0);
  return h.z + h.y * (k - 0.5) * (1.0 - abs(2.0 * h.z - 1.0));
}
vec3 BlendHue(vec3 a, vec3 b) { vec3 h = bl_toHsl(a); return bl_fromHsl(vec3(bl_toHsl(b).r, h.g, h.b)); }
vec3 BlendSaturation(vec3 a, vec3 b) { vec3 h = bl_toHsl(a); return bl_fromHsl(vec3(h.r, bl_toHsl(b).g, h.b)); }
vec3 BlendColor(vec3 a, vec3 b) { vec3 h = bl_toHsl(b); return bl_fromHsl(vec3(h.r, h.g, bl_toHsl(a).b)); }
vec3 BlendLuminosity(vec3 a, vec3 b) { vec3 h = bl_toHsl(a); return bl_fromHsl(vec3(h.r, h.g, bl_toHsl(b).b)); }
vec3 BlendTint(vec3 a, vec3 b) { return vec3(max(a.x, max(a.y, a.z))) * b; }
vec3 ApplyBlending(int mode, vec3 A, vec3 B, float opacity) {
  if (mode == 1) return mix(A, BlendDarken(A, B), opacity);
  if (mode == 2) return mix(A, BlendMultiply(A, B), opacity);
  if (mode == 3) return mix(A, BlendColorBurn(A, B), opacity);
  if (mode == 4) return mix(A, BlendSubtract(A, B), opacity);
  if (mode == 5) return mix(A, min(A, B), opacity);
  if (mode == 6) return mix(A, BlendLighten(A, B), opacity);
  if (mode == 7) return mix(A, BlendScreen(A, B), opacity);
  if (mode == 8) return mix(A, BlendColorDodge(A, B), opacity);
  if (mode == 9) return mix(A, BlendAdd(A, B), opacity);
  if (mode == 10) return mix(A, max(A, B), opacity);
  if (mode == 11) return mix(A, BlendOverlay(A, B), opacity);
  if (mode == 12) return mix(A, BlendSoftLight(A, B), opacity);
  if (mode == 13) return mix(A, BlendHardLight(A, B), opacity);
  if (mode == 14) return mix(A, BlendVividLight(A, B), opacity);
  if (mode == 15) return mix(A, BlendLinearLight(A, B), opacity);
  if (mode == 16) return mix(A, BlendPinLight(A, B), opacity);
  if (mode == 17) return mix(A, BlendHardMix(A, B), opacity);
  if (mode == 18) return mix(A, BlendDifference(A, B), opacity);
  if (mode == 19) return mix(A, BlendExclusion(A, B), opacity);
  if (mode == 20) return mix(A, BlendSubtract(A, B), opacity);
  if (mode == 21) return mix(A, BlendReflect(A, B), opacity);
  if (mode == 22) return mix(A, BlendGlow(A, B), opacity);
  if (mode == 23) return mix(A, BlendPhoenix(A, B), opacity);
  if (mode == 24) return mix(A, BlendAverage(A, B), opacity);
  if (mode == 25) return mix(A, BlendNegation(A, B), opacity);
  if (mode == 26) return mix(A, BlendHue(A, B), opacity);
  if (mode == 27) return mix(A, BlendSaturation(A, B), opacity);
  if (mode == 28) return mix(A, BlendColor(A, B), opacity);
  if (mode == 29) return mix(A, BlendLuminosity(A, B), opacity);
  if (mode == 30) return mix(A, BlendTint(A, B), opacity);
  if (mode == 31) return A + B * opacity;
  if (mode == 32) return A + A * B * opacity;
  return mix(A, B, opacity);
}
`;
  INC['common_composite.h'] = INC['common_blending.h'] + `
uniform vec2 g_CompositeOffset; // {"material":"compositeoffset","label":"ui_editor_properties_offset","default":"0 0"}
uniform vec3 g_CompositeColor; // {"material":"compositecolor","label":"ui_editor_properties_composite_color","default":"1 1 1"}
uniform float g_CompositeAlpha; // {"material":"compositealpha","label":"ui_editor_properties_composite_alpha","default":1}
vec2 ApplyCompositeOffset(vec2 uv, vec2 res) { return uv - g_CompositeOffset / res; }
vec4 ApplyComposite(vec4 A, vec4 B) {
#if COMPOSITEMONO
  B.rgb = vec3(dot(B.rgb, vec3(0.3, 0.59, 0.11)));
#endif
  B.rgb *= g_CompositeColor;
#if COMPOSITE == 1
  B.rgb = ApplyBlending(BLENDMODE, A.rgb, B.rgb, B.a * g_CompositeAlpha);
  B.a = max(A.a, B.a * g_CompositeAlpha);
#elif COMPOSITE == 2
  B.a *= g_CompositeAlpha;
  B.rgb = mix(B.rgb, A.rgb, A.a);
  B.a = max(A.a, B.a);
#elif COMPOSITE == 3
  B.a *= g_CompositeAlpha * (1.0 - A.a);
#else
  B.a *= g_CompositeAlpha;
#endif
  return B;
}
`;
  INC['common_fragment.h'] = `
#define FORMAT_RGBA8888 0
#define FORMAT_DXT5 4
#define FORMAT_DXT3 6
#define FORMAT_DXT1 7
#define FORMAT_RG88 8
#define FORMAT_R8 9
vec4 ConvertTexture0Format(vec4 c) {
#if TEX0FORMAT == FORMAT_RG88
  return c.rrrg;
#elif TEX0FORMAT == FORMAT_R8
  return vec4(1.0, 1.0, 1.0, c.r);
#else
  return c;
#endif
}
vec3 DecompressNormal(vec4 n) { vec2 xy = n.xy * 2.0 - 1.0; return vec3(xy, sqrt(max(0.0, 1.0 - dot(xy, xy)))); }
vec4 DecompressNormalWithMask(vec4 n) { vec2 xy = n.wy * 2.0 - 1.0; return vec4(xy, sqrt(max(0.0, 1.0 - dot(xy, xy))), n.r); }
`;
  INC['common_vertex.h'] = `
mat3 BuildTangentSpace(mat3 m, vec3 n, vec4 t) { return mat3(1.0); }
`;

  // ------------------------------------------------------------------ Préprocesseur

  function inline(src, files, depth, seen) {
    return src.replace(/^[ \t]*#[ \t]*(?:include|require)[ \t]+["<]?([^">\r\n]+)[">]?.*$/gm, function (m, name) {
      name = name.trim();
      if (depth > 8 || seen[name]) return '';
      seen[name] = 1;
      var text = files('shaders/' + name);
      if (text == null) text = INC[name] || '';
      return inline(text.replace(/\r/g, ''), files, depth + 1, seen);
    });
  }

  function loose(text) { try { return JSON.parse(text); } catch (e) { return null; } }

  /** Réglages décrits dans les commentaires : options (COMBO) et valeurs par défaut des variables. */
  function annotations(src) {
    var combos = {}, uniforms = {};
    src.replace(/\/\/\s*\[COMBO\]\s*(\{.*\})/g, function (m, j) {
      var d = loose(j);
      if (d && d.combo) combos[d.combo.toUpperCase()] = d.default === undefined ? 0 : d.default;
      return m;
    });
    src.replace(/uniform\s+(\w+)\s+(\w+)\s*(?:\[[^\]]*\])?\s*;[ \t]*(?:\/\/[ \t]*(\{.*\}))?/g, function (m, type, name, j) {
      var d = j ? loose(j) : null;
      if (d || !uniforms[name]) uniforms[name] = { type: type, meta: d || {} };
      return m;
    });
    return { combos: combos, uniforms: uniforms };
  }

  var TOKEN = /\s+|0[xX][0-9a-fA-F]+[uU]?|(?:\d+\.\d*|\.\d+)(?:[eE][+-]?\d+)?[fFhHlL]{0,2}|\d+[eE][+-]?\d+[fFhHlL]{0,2}|\d+[uUfFhHlL]?|[^\s\x00-\x40\x5b-\x5e\x60\x7b-\x7f][\w\u0080-￿]*|\+\+|--|<<=|>>=|<<|>>|<=|>=|==|!=|&&|\|\||\^\^|\+=|-=|\*=|\/=|%=|&=|\|=|\^=|##|[\s\S]/g;

  function tokens(text) {
    var out = [], m = text.match(TOKEN) || [];
    for (var i = 0; i < m.length; i++) if (!/^\s+$/.test(m[i])) out.push(m[i]);
    return out;
  }

  function isIdent(t) { return t !== undefined && /^[^\s\x00-\x40\x5b-\x5e\x60\x7b-\x7f]/.test(t); }

  function expand(list, macros, hidden) {
    var out = [];
    for (var i = 0; i < list.length; i++) {
      var t = list[i], m = isIdent(t) && Object.prototype.hasOwnProperty.call(macros, t) ? macros[t] : null;
      if (!m || hidden && hidden[t]) { out.push(t); continue; }
      var hide = Object.assign({}, hidden); hide[t] = 1;
      if (!m.args) { out.push.apply(out, expand(m.body, macros, hide)); continue; }
      if (list[i + 1] !== '(') { out.push(t); continue; }
      var depth = 0, args = [[]], j = i + 1;
      for (; j < list.length; j++) {
        var c = list[j];
        if (c === '(' || c === '[' || c === '{') { if (depth++ === 0) continue; }
        else if (c === ')' || c === ']' || c === '}') { if (--depth === 0) break; }
        else if (c === ',' && depth === 1) { args.push([]); continue; }
        args[args.length - 1].push(c);
      }
      var body = [];
      for (var k = 0; k < m.body.length; k++) {
        var at = m.args.indexOf(m.body[k]);
        if (at >= 0) body.push.apply(body, expand(args[at] || [], macros, hidden)); else body.push(m.body[k]);
      }
      out.push.apply(out, expand(body, macros, hide));
      i = j;
    }
    return out;
  }

  function condition(text, macros) {
    var list = tokens(text), out = [];
    for (var i = 0; i < list.length; i++) {
      if (list[i] === 'defined') {
        var paren = list[i + 1] === '(', name = paren ? list[i + 2] : list[i + 1];
        out.push(Object.prototype.hasOwnProperty.call(macros, name) ? '1' : '0');
        i += paren ? 3 : 1;
      } else out.push(list[i]);
    }
    out = expand(out, macros);
    var js = out.map(function (t) {
      if (isIdent(t)) return '0';
      if (/^[\d.]/.test(t)) return String(parseFloat(t) || 0);
      return /^(\+|-|\*|\/|%|<|>|<=|>=|==|!=|&&|\|\||!|\(|\)|&|\||\^|~|<<|>>|\?|:)$/.test(t) ? t : ' ';
    }).join(' ');
    try { return !!new Function('return (' + (js.trim() || '0') + ');')(); } catch (e) { return false; }
  }

  function preprocess(src, defines) {
    var macros = {}, out = [], stack = [], on = true;
    for (var d in defines) macros[d] = { body: tokens(String(defines[d])) };
    src = src.replace(/\r/g, '').replace(/\/\*[\s\S]*?\*\//g, ' ').replace(/\/\/.*$/gm, '').replace(/\\\n/g, ' ');
    var pending = [];
    function flush() { if (pending.length) { out.push.apply(out, expand(pending, macros)); pending = []; } }
    src.split('\n').forEach(function (line) {
      var m = /^\s*#\s*(\w+)\s*(.*)$/.exec(line);
      if (!m) { if (on) pending.push.apply(pending, tokens(line)); return; }
      var what = m[1], rest = m[2].trim();
      if (what !== 'define' && what !== 'undef' || on) flush();
      if (what === 'if') { stack.push({ up: on, done: false }); var c = on && condition(rest, macros); stack[stack.length - 1].done = c; on = c; }
      else if (what === 'ifdef' || what === 'ifndef') {
        var has = Object.prototype.hasOwnProperty.call(macros, rest.split(/\s/)[0]);
        stack.push({ up: on, done: false });
        on = on && (what === 'ifdef' ? has : !has); stack[stack.length - 1].done = on;
      }
      else if (what === 'elif') { var s = stack[stack.length - 1]; if (s) { on = s.up && !s.done && condition(rest, macros); if (on) s.done = true; } }
      else if (what === 'else') { var e = stack[stack.length - 1]; if (e) { on = e.up && !e.done; e.done = true; } }
      else if (what === 'endif') { var p = stack.pop(); on = p ? p.up : true; }
      else if (what === 'define' && on) {
        var f = /^([^\s(]+)\(([^)]*)\)\s*(.*)$/.exec(rest);
        if (f) macros[f[1]] = { args: f[2].split(',').map(function (a) { return a.trim(); }).filter(Boolean), body: tokens(f[3]) };
        else { var o = /^(\S+)\s*(.*)$/.exec(rest); if (o) macros[o[1]] = { body: tokens(o[2]) }; }
      }
      else if (what === 'undef' && on) delete macros[rest];
    });
    flush();
    return out;
  }

  // ------------------------------------------------------------------ Lecture typée

  var HLSL = { float2: 'vec2', float3: 'vec3', float4: 'vec4', float2x2: 'mat2', float3x3: 'mat3', float4x4: 'mat4', half: 'float', half2: 'vec2', half3: 'vec3', half4: 'vec4',
    int2: 'ivec2', int3: 'ivec3', int4: 'ivec4', double: 'float', fixed: 'float', bool2: 'bvec2', bool3: 'bvec3', bool4: 'bvec4' };
  var TYPES = {};
  'void float int uint bool vec2 vec3 vec4 ivec2 ivec3 ivec4 uvec2 uvec3 uvec4 bvec2 bvec3 bvec4 mat2 mat3 mat4 sampler2D samplerCube sampler2DShadow'.split(' ').forEach(function (t) { TYPES[t] = 1; });
  var QUAL = {};
  'const in out inout uniform varying attribute highp mediump lowp static flat smooth centroid invariant extern inline'.split(' ').forEach(function (t) { QUAL[t] = 1; });
  var RESERVED = {};
  ('sample active common partition filter input output half fixed superp smooth flat resource patch noperspective coherent volatile restrict readonly writeonly subroutine asm class union enum typedef template this packed goto ' +
   'inline noinline public static extern external interface long short double unsigned using namespace cast hvec2 dvec2 fvec2 texture sizeof layout centroid case default switch ' +
   'mod round trunc inverse transpose determinant isnan sinh cosh tanh textureSize texelFetch outerProduct').split(' ').forEach(function (t) { RESERVED[t] = 1; });
  var GEN = {};
  ('sin cos tan asin acos atan sinh cosh tanh exp log exp2 log2 sqrt inversesqrt abs sign floor ceil trunc round fract mod min max clamp mix step smoothstep pow radians degrees ' +
   'normalize reflect faceforward dFdx dFdy fwidth').split(' ').forEach(function (t) { GEN[t] = t; });
  GEN.frac = 'fract'; GEN.lerp = 'mix'; GEN.atan2 = 'atan'; GEN.fmod = 'mod'; GEN.ddx = 'dFdx'; GEN.ddy = 'dFdy'; GEN.rsqrt = 'inversesqrt';

  function size(t) { var m = /^[iub]?vec(\d)$/.exec(t); return m ? +m[1] : t === 'float' || t === 'int' || t === 'uint' || t === 'bool' ? 1 : 0; }
  function isMat(t) { return /^mat\d$/.test(t || ''); }
  function integral(t) { return t === 'int' || t === 'uint' || /^[iu]vec/.test(t || ''); }

  function coerce(e, to) {
    var from = e.t;
    if (!to || !from || from === to || to === 'void' || /\[\]$/.test(to) || /\[\]$/.test(from) || /^sampler/.test(to)) return e;
    var n = size(to), m = size(from), s = e.s;
    if (isMat(to)) return isMat(from) || m === 1 ? { s: to + '(' + s + ')', t: to } : e;
    if (!n || !m && !isMat(from)) return e;
    if (isMat(from)) return e;
    if (to === 'bool') return { s: m === 1 ? '(' + s + (from === 'float' ? ' != 0.0)' : from === 'uint' ? ' != 0u)' : ' != 0)') : 'any(notEqual(' + s + ', ' + from + '(0)))', t: to };
    if (n === 1) {
      if (m > 1) { s = s + '.x'; from = /^i/.test(from) ? 'int' : /^u/.test(from) ? 'uint' : /^b/.test(from) ? 'bool' : 'float'; if (from === to) return { s: s, t: to }; }
      if (to === 'float' && /^\d+$/.test(s)) return { s: s + '.0', t: to };
      return { s: to + '(' + s + ')', t: to };
    }
    if (m === 1) return { s: to + '(' + s + ')', t: to };
    if (m > n) { s = s + '.' + 'xyzw'.slice(0, n); return (/^[iub]/.exec(from) || '')[0] === (/^[iub]/.exec(to) || '')[0] ? { s: s, t: to } : { s: to + '(' + s + ')', t: to }; }
    if (m < n) return { s: to + '(' + s + ', 0' + (n - m > 1 ? ', 0' + (n - m > 2 ? ', 0' : '') : '') + ')', t: to };
    return { s: to + '(' + s + ')', t: to };
  }

  function Parser(list, stage, varyingsIn) {
    this.k = list; this.i = 0; this.stage = stage; this.scopes = [{}]; this.funcs = {}; this.structs = {}; this.consts = [{}];
    this.varyings = {}; this.varyingsIn = varyingsIn || {}; this.prologue = []; this.ret = null; this.uniforms = {}; this.hoisted = ''; // réglages déclarés en tête : les fichiers inclus s'en servent avant leur déclaration
   
    this.declare('gl_FragColor', 'vec4'); this.declare('gl_FragCoord', 'vec4'); this.declare('gl_Position', 'vec4'); this.declare('gl_PointSize', 'float');
  }
  var P = Parser.prototype;
  P.peek = function (n) { return this.k[this.i + (n || 0)]; };
  P.next = function () { return this.k[this.i++]; };
  P.eat = function (t) { if (this.k[this.i] !== t) throw new Error('« ' + t + ' » attendu, « ' + this.k.slice(Math.max(0, this.i - 4), this.i + 4).join(' ') + ' » trouvé'); this.i++; };
  P.is = function (t) { if (this.k[this.i] === t) { this.i++; return true; } return false; };
  P.declare = function (n, t) { this.scopes[this.scopes.length - 1][n] = t; };
  P.lookup = function (n) { for (var i = this.scopes.length - 1; i >= 0; i--) if (Object.prototype.hasOwnProperty.call(this.scopes[i], n)) return this.scopes[i][n]; return null; };
  P.name = function (n) {
    if (n === 'gl_FragColor') return 'we_Frag';
    if (RESERVED[n] || GEN[n] || /[^\w]/.test(n) || /__/.test(n)) return 'w_' + n.replace(/[^\w]/g, function (c) { return 'u' + c.charCodeAt(0).toString(16); }).replace(/_+/g, '_');
    return n;
  };
  P.type = function (t) { t = HLSL[t] || t; return TYPES[t] || this.structs[t] ? t : null; };

  P.unit = function () {
    var out = '';
    while (this.i < this.k.length) out += this.external();
    return out;
  };

  P.external = function () {
    if (this.is(';')) return '';
    if (this.peek() === 'precision') { while (this.next() !== ';'); return ''; }
    if (this.peek() === 'struct') return this.struct();
    if (this.peek() === 'layout') { this.next(); this.eat('('); while (this.next() !== ')'); }
    var q = {};
    while (QUAL[this.peek()]) q[this.next()] = 1;
    var raw = this.next(), t = this.type(raw);
    if (!t) throw new Error('type inconnu « ' + raw + ' »');
    if (this.is(';')) return '';
    if (isIdent(this.peek()) && this.peek(1) === '(') return this.func(t);
    return this.globals(q, t);
  };

  P.struct = function () {
    this.next();
    var n = this.next(), f = {}, s = 'struct ' + n + ' {\n';
    this.eat('{');
    while (!this.is('}')) {
      while (QUAL[this.peek()]) this.next();
      var t = this.type(this.next());
      do { var v = this.next(), a = ''; if (this.is('[')) { a = '[' + this.expr().s + ']'; this.eat(']'); } f[v] = t + (a ? '[]' : ''); s += t + ' ' + v + a + ';\n'; } while (this.is(','));
      this.eat(';');
    }
    this.structs[n] = f;
    this.is(';');
    return s + '};\n';
  };

  P.globals = function (q, t) {
    var out = '';
    do {
      var raw = this.next(), n = this.name(raw), a = '';
      while (this.is('[')) { a += '[' + (this.peek() === ']' ? '' : coerce(this.ternary(), 'int').s) + ']'; this.eat(']'); }
      var full = t + (a ? '[]' : '');
      if (q.uniform) {
        this.declare(raw, full); this.uniforms[raw] = { type: t, name: n, array: a };
        if (this.is('=')) this.init(t, a);
        this.hoisted += 'uniform ' + (/^sampler/.test(t) ? '' : 'highp ') + t + ' ' + n + a + ';\n';
      } else if (q.attribute || q.in && this.stage === 'vert') { this.declare(raw, full); out += 'in ' + t + ' ' + n + a + ';\n'; }
      else if (q.varying || q.in || q.out) {
        this.declare(raw, full);
        var flat = integral(t) ? 'flat ' : '';
        if (this.stage === 'vert') { this.varyings[raw] = { t: t, a: a }; out += flat + 'out ' + t + ' io_' + n + a + ';\n' + t + ' ' + n + a + ';\n'; }
        else {
          // Le type du sommet fait foi ; la copie locale peut être modifiée par l'effet, ce que le navigateur interdit sinon.
          var v = this.varyingsIn[raw];
          out += t + ' ' + n + a + ';\n';
          if (v && (!!v.a === !!a)) {
            out += (integral(v.t) ? 'flat ' : '') + 'in ' + v.t + ' io_' + n + v.a + ';\n';
            this.prologue.push(a ? n + ' = io_' + n + ';' : n + ' = ' + coerce({ s: 'io_' + n, t: v.t }, t).s + ';');
          } else this.prologue.push(a ? '' : n + ' = ' + t + '(0);');
        }
      } else {
        var init = this.is('=') ? this.init(t, a) : null;
        this.declare(raw, full);
        if (init != null && this.constant(init)) { this.consts[0][n] = 1; out += (q.const ? 'const ' : '') + t + ' ' + n + a + ' = ' + init + ';\n'; }
        else { out += t + ' ' + n + a + ';\n'; if (init != null) this.prologue.push(n + ' = ' + init + ';'); }
      }
    } while (this.is(','));
    this.eat(';');
    return out;
  };

  P.constant = function (s) {
    var self = this;
    return !(s.match(/[A-Za-z_]\w*/g) || []).some(function (w) {
      return !(TYPES[w] || /^[eExyzwrgbaf]+$/.test(w) || GEN[w] || self.consts.some(function (c) { return c[w]; }));
    });
  };

  P.init = function (t, a) {
    if (this.peek() === '{') {
      var items = [];
      this.next();
      while (!this.is('}')) { items.push(coerce(this.assign(), t).s); this.is(','); }
      return a ? t + '[](' + items.join(', ') + ')' : t + '(' + items.join(', ') + ')';
    }
    var e = this.assign();
    return a ? e.s : coerce(e, t).s;
  };

  P.func = function (t) {
    var raw = this.next(), ps = [], sig = [];
    this.eat('(');
    this.scopes.push({}); this.consts.push({});
    while (!this.is(')')) {
      var q = [];
      while (QUAL[this.peek()]) { var w = this.next(); if (w === 'in' || w === 'out' || w === 'inout') q.push(w); }
      var pt = this.type(this.next());
      if (pt === 'void') continue;
      if (!pt) throw new Error('paramètre de type inconnu');
      var pn = isIdent(this.peek()) ? this.next() : 'p' + ps.length, a = '';
      while (this.is('[')) { a += '[' + (this.peek() === ']' ? '' : this.ternary().s) + ']'; this.eat(']'); }
      this.declare(pn, pt + (a ? '[]' : ''));
      ps.push((q[0] ? q[0] + ' ' : '') + pt + ' ' + this.name(pn) + a);
      sig.push({ t: pt + (a ? '[]' : ''), out: q[0] === 'out' || q[0] === 'inout' });
      this.is(',');
    }
    var f = this.funcs[raw] = this.funcs[raw] || [], key = JSON.stringify(sig);
    if (!f.some(function (o) { return o.key === key; })) f.push({ key: key, sig: sig, t: t });
    var main = raw === 'main', head = t + ' ' + (main ? 'main' : 'f_' + raw.replace(/[^\w]|__/g, 'u')) + '(' + ps.join(', ') + ')';
    if (this.is(';')) { this.scopes.pop(); this.consts.pop(); return head + ';\n'; }
    this.ret = t;
    this.eat('{');
    var body = '', exit = '';
    if (main && this.stage === 'vert') for (var v in this.varyings) exit += 'io_' + this.name(v) + ' = ' + this.name(v) + ';\n';
    this.mainExit = main ? exit : '';
    while (!this.is('}')) body += this.statement();
    this.scopes.pop(); this.consts.pop();
    if (main) body = this.prologue.join('\n') + '\n' + body + exit;
    return head + ' {\n' + body + '}\n';
  };

  P.block = function () { this.scopes.push({}); this.consts.push({}); var s = this.statement(); this.scopes.pop(); this.consts.pop(); return s; };

  P.statement = function () {
    var t = this.peek(), s;
    if (t === undefined) throw new Error('fin inattendue');
    if (t === ';') { this.next(); return ';\n'; }
    if (t === '{') {
      this.next(); this.scopes.push({}); this.consts.push({}); s = '{\n';
      while (!this.is('}')) s += this.statement();
      this.scopes.pop(); this.consts.pop();
      return s + '}\n';
    }
    if (t === '[') { while (this.next() !== ']'); return this.statement(); } // attributs HLSL : [unroll]…
    if (t === 'if') {
      this.next(); this.eat('('); var c = coerce(this.expr(), 'bool').s; this.eat(')');
      s = 'if (' + c + ') {\n' + this.block() + '}\n';
      if (this.is('else')) s += 'else {\n' + this.block() + '}\n';
      return s;
    }
    if (t === 'while') { this.next(); this.eat('('); var w = coerce(this.expr(), 'bool').s; this.eat(')'); return 'while (' + w + ') {\n' + this.block() + '}\n'; }
    if (t === 'do') {
      this.next(); var b = this.block(); this.eat('while'); this.eat('('); var dw = coerce(this.expr(), 'bool').s; this.eat(')'); this.eat(';');
      return 'do {\n' + b + '} while (' + dw + ');\n';
    }
    if (t === 'for') {
      this.next(); this.eat('('); this.scopes.push({}); this.consts.push({});
      var init = this.peek() === ';' ? (this.next(), ';') : this.simple().trim();
      var cond = this.peek() === ';' ? '' : coerce(this.expr(), 'bool').s; this.eat(';');
      var step = this.peek() === ')' ? '' : this.expr().s; this.eat(')');
      s = 'for (' + init + ' ' + cond + '; ' + step + ') {\n' + this.statement() + '}\n';
      this.scopes.pop(); this.consts.pop();
      return s;
    }
    if (t === 'return') {
      this.next();
      if (this.is(';')) return this.mainExit ? '{\n' + this.mainExit + 'return;\n}\n' : 'return;\n';
      var r = coerce(this.expr(), this.ret).s; this.eat(';');
      return 'return ' + r + ';\n';
    }
    if (t === 'break' || t === 'continue' || t === 'discard') { this.next(); this.eat(';'); return t + ';\n'; }
    return this.simple();
  };

  P.simple = function () {
    var at = this.i, q = {};
    while (QUAL[this.peek()]) q[this.next()] = 1;
    var t = this.type(this.peek());
    if (t && isIdent(this.peek(1))) {
      this.next();
      var out = '';
      do {
        var raw = this.next(), n = this.name(raw), a = '';
        while (this.is('[')) { a += '[' + (this.peek() === ']' ? '' : coerce(this.ternary(), 'int').s) + ']'; this.eat(']'); }
        var init = this.is('=') ? this.init(t, a) : null;
        // La valeur est lue avant de déclarer le nom : « float x = x(…) » et les masquages restent justes.
        this.declare(raw, t + (a ? '[]' : ''));
        var k = q.const && init != null && this.constant(init);
        this.consts[this.consts.length - 1][n] = k ? 1 : 0;
        var zero = init == null && !a && !this.structs[t] ? t + '(0)' : init;
        out += (out ? ', ' : (k ? 'const ' : '') + t + ' ') + n + a + (zero != null ? ' = ' + zero : '');
      } while (this.is(','));
      this.eat(';');
      return out + ';\n';
    }
    this.i = at;
    var e = this.expr(); this.eat(';');
    return e.s + ';\n';
  };

  P.expr = function () {
    var e = this.assign();
    while (this.is(',')) { var r = this.assign(); e = { s: e.s + ', ' + r.s, t: r.t }; }
    return e;
  };

  P.assign = function () {
    var l = this.ternary(), op = this.peek();
    if (!/^(=|\+=|-=|\*=|\/=|%=|&=|\|=|\^=|<<=|>>=)$/.test(op || '')) return l;
    this.next();
    var r = this.assign();
    if (op === '=') return { s: l.s + ' = ' + coerce(r, l.t).s, t: l.t };
    if (op === '%=' && !integral(l.t)) return { s: l.s + ' = mod(' + l.s + ', ' + coerce(r, size(r.t) === 1 ? 'float' : l.t).s + ')', t: l.t };
    if (isMat(r.t) && size(l.t) > 1 || isMat(l.t)) return { s: l.s + ' ' + op + ' ' + (size(r.t) === 1 ? coerce(r, 'float').s : r.s), t: l.t };
    if (size(l.t) > 1 && size(r.t) === 1) r = coerce(r, integral(l.t) ? 'int' : 'float'); else r = coerce(r, l.t);
    return { s: l.s + ' ' + op + ' ' + r.s, t: l.t };
  };

  P.ternary = function () {
    var c = this.binary(0);
    if (!this.is('?')) return c;
    var a = this.assign(); this.eat(':'); var b = this.assign(), t = this.join(a.t, b.t);
    return { s: '(' + coerce(c, 'bool').s + ' ? ' + coerce(a, t).s + ' : ' + coerce(b, t).s + ')', t: t };
  };

  /** Type commun de deux valeurs, comme le fait le langage d'origine (le plus petit vecteur l'emporte). */
  P.join = function (a, b) {
    if (!a || !b) return a && b;
    if (a === b) return a;
    var n = size(a), m = size(b);
    if (!n || !m) return isMat(a) ? a : isMat(b) ? b : null;
    var k = n === 1 ? m : m === 1 ? n : Math.min(n, m), whole = (integral(a) || /^b/.test(a)) && (integral(b) || /^b/.test(b));
    return k === 1 ? (whole ? 'int' : 'float') : (whole ? 'ivec' : 'vec') + k;
  };

  var LEVELS = [['||'], ['^^'], ['&&'], ['|'], ['^'], ['&'], ['==', '!='], ['<', '>', '<=', '>='], ['<<', '>>'], ['+', '-'], ['*', '/', '%']];
  P.binary = function (level) {
    if (level >= LEVELS.length) return this.unary();
    var l = this.binary(level + 1);
    while (LEVELS[level].indexOf(this.peek()) >= 0) { var op = this.next(); l = this.combine(op, l, this.binary(level + 1)); }
    return l;
  };

  P.combine = function (op, a, b) {
    function raw(t) { return { s: '(' + a.s + ' ' + op + ' ' + b.s + ')', t: t }; }
    if (op === '&&' || op === '||' || op === '^^') { a = coerce(a, 'bool'); b = coerce(b, 'bool'); return raw('bool'); }
    if (!a.t || !b.t) return raw(/^[<>=!]/.test(op) && op.length < 3 && op !== '<<' && op !== '>>' ? 'bool' : null);
    var t = this.join(a.t, b.t);
    if (op === '==' || op === '!=' || op === '<' || op === '>' || op === '<=' || op === '>=') {
      if (a.t === 'bool' && b.t === 'bool') return raw('bool');
      if (size(t) > 1 && op !== '==' && op !== '!=') t = 'float';
      a = coerce(a, t); b = coerce(b, t);
      return raw('bool');
    }
    if (/^([&|^]|<<|>>)$/.test(op)) { a = coerce(a, 'int'); b = coerce(b, 'int'); return raw('int'); }
    if (op === '%') {
      if (t && integral(t)) { a = coerce(a, t); b = coerce(b, t); return raw(t); }
      return { s: 'mod(' + coerce(a, t).s + ', ' + coerce(b, t).s + ')', t: t };
    }
    if (isMat(a.t) || isMat(b.t)) {
      if (isMat(a.t) && isMat(b.t)) return raw(a.t);
      var v = isMat(a.t) ? b : a, mt = isMat(a.t) ? a.t : b.t;
      if (size(v.t) === 1) { if (v === a) a = coerce(a, 'float'); else b = coerce(b, 'float'); return raw(mt); }
      var vt = 'vec' + mt.slice(3);
      if (v === a) a = coerce(a, vt); else b = coerce(b, vt);
      return raw(vt);
    }
    if (!t) return raw(null);
    var scalar = integral(t) ? 'int' : 'float';
    a = coerce(a, size(a.t) === 1 ? scalar : t); b = coerce(b, size(b.t) === 1 ? scalar : t);
    return raw(t);
  };

  P.unary = function () {
    var t = this.peek();
    if (t === '-' || t === '+' || t === '~') { this.next(); var e = this.unary(); if (e.t === 'bool') e = coerce(e, 'int'); return t === '+' ? e : { s: '(' + t + e.s + ')', t: e.t }; }
    if (t === '!') { this.next(); return { s: '(!' + coerce(this.unary(), 'bool').s + ')', t: 'bool' }; }
    if (t === '++' || t === '--') { this.next(); var u = this.unary(); return { s: t + u.s, t: u.t }; }
    if (t === '(') { // conversion à la C : (float)x
      var c = this.type(this.peek(1));
      if (c && this.peek(2) === ')') { this.next(); this.next(); this.next(); return coerce(this.unary(), c); }
    }
    return this.postfix(this.primary());
  };

  P.postfix = function (e) {
    for (;;) {
      var t = this.peek();
      if (t === '.') {
        this.next(); var f = this.next();
        if (this.peek() === '(') { this.next(); this.eat(')'); e = { s: e.s + '.length()', t: 'int' }; continue; }
        if (e.t && this.structs[e.t]) { e = { s: e.s + '.' + f, t: this.structs[e.t][f] }; continue; }
        if (size(e.t) === 1) { e = f.length === 1 ? e : coerce(e, 'vec' + f.length); continue; }
        var base = e.t && size(e.t) ? (/^[iub]/.exec(e.t) || [''])[0] : null;
        e = { s: e.s + '.' + f, t: base === null ? null : f.length === 1 ? { '': 'float', i: 'int', u: 'uint', b: 'bool' }[base] : base + 'vec' + f.length };
      } else if (t === '[') {
        this.next(); var i = coerce(this.expr(), 'int'); this.eat(']');
        var et = !e.t ? null : /\[\]$/.test(e.t) ? e.t.slice(0, -2) : isMat(e.t) ? 'vec' + e.t.slice(3) : /^i/.test(e.t) ? 'int' : 'float';
        e = { s: e.s + '[' + i.s + ']', t: et };
      } else if (t === '++' || t === '--') { this.next(); e = { s: e.s + t, t: e.t }; }
      else return e;
    }
  };

  P.primary = function () {
    var t = this.next();
    if (t === '(') { var e = this.expr(); this.eat(')'); return /^\(.*\)$/.test(e.s) && !/^\([^()]*\).*\(/.test(e.s) ? e : { s: '(' + e.s + ')', t: e.t }; }
    if (/^[\d.]/.test(t || '')) {
      if (/^0[xX]/.test(t)) return { s: t, t: 'int' };
      if (/^\d+[uU]$/.test(t)) return { s: t, t: 'uint' };
      if (/^\d+$/.test(t)) return { s: String(parseInt(t, 10)), t: 'int' };
      var n = t.replace(/[fFhHlL]+$/, '');
      return { s: /[.eE]/.test(n) ? n : n + '.0', t: 'float' };
    }
    if (t === 'true' || t === 'false') return { s: t, t: 'bool' };
    if (!isIdent(t)) throw new Error('expression inattendue près de « ' + this.k.slice(Math.max(0, this.i - 5), this.i + 3).join(' ') + ' »');
    if (this.peek() === '(') return this.call(t);
    var ty = this.type(t);
    if (ty && this.peek() === '[') { this.next(); while (this.next() !== ']'); this.eat('('); var items = []; while (!this.is(')')) { items.push(coerce(this.assign(), ty).s); this.is(','); } return { s: ty + '[](' + items.join(', ') + ')', t: ty + '[]' }; }
    return { s: this.name(t), t: this.lookup(t) };
  };

  P.call = function (n) {
    this.eat('(');
    var a = [];
    while (!this.is(')')) { a.push(this.assign()); this.is(','); }
    function j(list) { return list.map(function (e) { return e.s; }).join(', '); }
    var c = this.type(n);
    if (c) {
      if (size(c) > 1 && a.length === 1 && size(a[0].t) && size(a[0].t) !== size(c)) return coerce(a[0], c);
      if (c === 'float' && a.length === 1 && size(a[0].t) > 1) return coerce(a[0], c);
      if (size(c) > 1 && a.length > 1) { // composantes en trop : tronquées
        var total = 0, keep = [], known = true;
        for (var x = 0; x < a.length; x++) { var z = size(a[x].t); if (!z) known = false; if (known && total >= size(c)) break; keep.push(a[x]); total += z; }
        if (known && total < size(c)) while (total++ < size(c)) keep.push({ s: '0.0', t: 'float' });
        a = keep;
      }
      return { s: c + '(' + j(a) + ')', t: c };
    }
    if (this.funcs[n]) {
      var self = this, best = null, score = -1;
      this.funcs[n].forEach(function (f) {
        if (f.sig.length !== a.length) return;
        var s = 0; f.sig.forEach(function (p, i) { if (a[i].t === p.t) s += 3; else if (size(a[i].t) && size(a[i].t) === size(p.t)) s += 1; });
        if (s > score) { score = s; best = f; }
      });
      if (!best) best = this.funcs[n][0];
      a = a.map(function (e, i) { return best.sig[i] && !best.sig[i].out ? coerce(e, best.sig[i].t) : e; });
      return { s: 'f_' + n.replace(/[^\w]|__/g, 'u') + '(' + j(a) + ')', t: best.t };
    }
    if (/^(texSample2D|texture2D|texture|tex2D)$/.test(n)) return { s: 'texture(' + a[0].s + ', ' + coerce(a[1], 'vec2').s + (a[2] ? ', ' + coerce(a[2], 'float').s : '') + ')', t: 'vec4' };
    if (/^(texSample2DLod|texture2DLod|texture2DLodEXT|textureLod|tex2Dlod)$/.test(n))
      return a.length < 3 ? { s: 'texture(' + a[0].s + ', ' + coerce(a[1], 'vec2').s + ')', t: 'vec4' } : { s: 'textureLod(' + a[0].s + ', ' + coerce(a[1], 'vec2').s + ', ' + coerce(a[2], 'float').s + ')', t: 'vec4' };
    if (n === 'texelFetch') return { s: 'texelFetch(' + a[0].s + ', ' + coerce(a[1], 'ivec2').s + ', ' + coerce(a[2] || { s: '0', t: 'int' }, 'int').s + ')', t: 'vec4' };
    if (n === 'mul') {
      var l = a[0], r = a[1];
      if (isMat(r.t) && size(l.t)) l = coerce(l, 'vec' + r.t.slice(3)); else if (isMat(l.t) && size(r.t)) r = coerce(r, 'vec' + l.t.slice(3));
      return { s: '(' + r.s + ' * ' + l.s + ')', t: isMat(l.t) && isMat(r.t) ? l.t : isMat(l.t) ? 'vec' + l.t.slice(3) : isMat(r.t) ? 'vec' + r.t.slice(3) : this.join(l.t, r.t) };
    }
    var cast = /^CAST([234])$/.exec(n);
    if (cast) return coerce(a[0], 'vec' + cast[1]);
    cast = /^CAST([234])X\1$/.exec(n);
    if (cast) return { s: 'mat' + cast[1] + '(' + a[0].s + ')', t: 'mat' + cast[1] };
    if (n === 'saturate') { var st = a[0].t && integral(a[0].t) ? 'float' : a[0].t; return { s: 'clamp(' + coerce(a[0], st).s + ', 0.0, 1.0)', t: st }; }
    if (n === 'log10') { var lt = integral(a[0].t) ? 'float' : a[0].t; return { s: '(log(' + coerce(a[0], lt).s + ') * 0.4342944819)', t: lt }; }
    if (n === 'dot' || n === 'distance') { var d = this.join(a[0].t, a[1].t); if (d && integral(d)) d = d.replace('i', '') || 'float'; return { s: n + '(' + coerce(a[0], d).s + ', ' + coerce(a[1], d).s + ')', t: 'float' }; }
    if (n === 'length') return { s: 'length(' + (integral(a[0].t) ? coerce(a[0], 'float').s : a[0].s) + ')', t: 'float' };
    if (n === 'cross') return { s: 'cross(' + coerce(a[0], 'vec3').s + ', ' + coerce(a[1], 'vec3').s + ')', t: 'vec3' };
    if (n === 'refract') return { s: 'refract(' + a[0].s + ', ' + a[1].s + ', ' + coerce(a[2], 'float').s + ')', t: a[0].t };
    if (n === 'inverse' || n === 'transpose') return { s: n + '(' + j(a) + ')', t: a[0].t };
    if (n === 'determinant') return { s: n + '(' + j(a) + ')', t: 'float' };
    if (n === 'any' || n === 'all') return { s: n + '(' + j(a) + ')', t: 'bool' };
    if (/^(lessThan|greaterThan|lessThanEqual|greaterThanEqual|equal|notEqual|not|isnan|isinf)$/.test(n)) return { s: n + '(' + j(a) + ')', t: size(a[0].t) > 1 ? 'bvec' + size(a[0].t) : 'bool' };
    if (n === 'textureSize') return { s: 'textureSize(' + a[0].s + ', 0)', t: 'ivec2' };
    if (GEN[n]) {
      var t = a[0] ? a[0].t : null;
      for (var i = 1; i < a.length; i++) t = this.join(t, a[i].t);
      if (t && (integral(t) || /^b/.test(t)) && !/^(min|max|clamp|abs|sign)$/.test(n)) t = size(t) === 1 ? 'float' : 'vec' + size(t);
      if (t === 'bool') t = 'int';
      return { s: GEN[n] + '(' + j(t ? a.map(function (e) { return coerce(e, t); }) : a) + ')', t: t };
    }
    throw new Error('fonction inconnue « ' + n + ' »');
  };

  // ------------------------------------------------------------------ Assemblage

  var HEAD = '#version 300 es\nprecision highp float;\nprecision highp int;\nprecision highp sampler2D;\n';

  /** Renvoie { vert, frag, uniforms } ; « files » donne le texte d'un fichier du fond, « defines » les options choisies. */
  function translate(vert, frag, defines, files) {
    var base = { GLSL: 1, HLSL: 0, PLATFORM_ANDROID: 0, HLSL_SM40: 0 }, d = Object.assign(base, defines);
    delete d.HLSL_SM30;
    var v = new Parser(preprocess(inline(vert, files, 0, {}), d), 'vert'), vs = v.unit();
    var f = new Parser(preprocess(inline(frag, files, 0, {}), d), 'frag', v.varyings), fs = f.unit();
    return { vert: HEAD + v.hoisted + vs, frag: HEAD + 'out vec4 we_Frag;\n' + f.hoisted + fs, uniforms: Object.assign({}, v.uniforms, f.uniforms) };
  }

  function describe(vert, frag, files) {
    var a = annotations(inline(vert, files, 0, {})), b = annotations(inline(frag, files, 0, {}));
    for (var n in a.uniforms) if (!b.uniforms[n] || !Object.keys(b.uniforms[n].meta).length) b.uniforms[n] = a.uniforms[n];
    return { combos: Object.assign(a.combos, b.combos), uniforms: b.uniforms };
  }

  return { translate: translate, describe: describe };
})();
if (typeof module !== 'undefined') module.exports = SceneGLSL;
