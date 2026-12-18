// The light of 传声. The orb is a ball of dark glass: silken petals of colour turn inside it and cross
// in a white heart. The rim is light that runs round the edge of the whole screen while it listens.
// The Android and Windows apps run the same sums.

export type Mood = 'idle' | 'live' | 'cancel' | 'off';

const vertex = 'attribute vec2 p;void main(){gl_Position=vec4(p,0.,1.);}';

export const ORB = `
precision highp float;
uniform float size, t, level, heat, dim, day;

// One length of silk lying along x: two travelling waves are its borders, and where they cross it
// turns over. One border is lit, from there the light melts across it; seen edge-on it is brightest.
float silk(vec2 q, float n, float lift) {
  float ends = pow(max(0., 1. - q.x * q.x * .86), 1.2);
  float a = ends * lift * (.56 * sin(q.x * 1.5 + t * .62 + n * 1.9) + .14 * sin(q.x * 2.9 - t * .47 + n * 2.7));
  float b = ends * lift * (.60 * sin(q.x * 1.3 - t * .53 + n * 3.1 + 1.2) + .12 * sin(q.x * 3.1 + t * .71 + n));
  float wide = b - a, half_ = sqrt(wide * wide * .25 + .0028), u = (q.y - (a + b) * .5) / half_;
  float side = wide / sqrt(wide * wide + .05);       // which border is lit; changes over gently in the fold
  float k = .5 + .5 * u * side;                      // 0 at the lit border, 1 at the other
  float soft = (.055 + .035 * sin(q.x * 2. + t * .4 + n)) / half_; // crisp in one place, melting in another
  float over = 1. - smoothstep(1. - min(soft, .85), 1. + soft * 1.3, abs(u));
  return over * (1. - .85 * smoothstep(.1, 1., k) * abs(side)) * (.70 + .14 * exp(-half_ * 6.)) * smoothstep(0., .3, ends);
}

void main() {
  vec2 p = (gl_FragCoord.xy / size - .5) * 2.;
  float px = 2. / size, r = .66 + .012 * sin(t * .9) + .03 * level, d = length(p), o = d - r;
  vec2 q = p / r;
  float e = min(length(q), 1.), ball = sqrt(1. - e * e);
  float inside = smoothstep(px, -px, o);

  vec3 rose = vec3(1., .13, .36), mint = vec3(.06, .86, .56), blue = vec3(.08, .46, 1.), violet = vec3(.56, .26, 1.), sky = vec3(.28, .86, 1.);

  // The glass: nearly black, each side stained by the colour that lives there.
  float turn = t * .22;
  vec3 stain = rose * pow(.5 + .5 * cos(atan(q.y, q.x) - turn - 2.7), 2.) + mint * pow(.5 + .5 * cos(atan(q.y, q.x) - turn - .7), 2.) + blue * pow(.5 + .5 * cos(atan(q.y, q.x) - turn + 1.4), 2.);
  vec3 c = vec3(.012, .016, .045) + stain * (.10 + .34 * pow(e, 3.));

  // All of it drifts in one slow current, pulled towards the rim as if behind a lens.
  vec2 s = q * (.86 + .26 * e * e);
  s += .13 * vec2(sin(s.y * 2.3 + t * .41), sin(s.x * 2.1 - t * .36 + 1.));
  s += .06 * vec2(sin(s.y * 4.1 - t * .57 + 2.), sin(s.x * 4.6 + t * .49));
  float lift = .95 + .55 * level, sum = 0.;
  for (int i = 0; i < 4; i++) {
    float n = float(i);
    vec3 hue = i == 0 ? blue : i == 1 ? mint : i == 2 ? rose : violet;
    float way = -.5 + n * .36 + .5 * sin(t * .13) + .22 * sin(t * (.19 + .03 * n) + n * 2.2); // it sways, it does not spin
    float m = silk(mat2(cos(way), -sin(way), sin(way), cos(way)) * s, n, lift);
    sum += m;
    vec3 glow = mix(hue, vec3(1.), .30 * m * m) * m * (.92 + .35 * level);
    c = mix(1. - (1. - c) * (1. - clamp(glow, 0., 1.)), max(c, glow), .35); // light laid over light, its colour kept
  }
  // Where the folds lie together the light runs white, softly and only there.
  float h = length(s * vec2(.8, 1.15));
  c += vec3(.96, .97, 1.) * (smoothstep(1., 2.4, sum) * .22 + exp(-h * h / (.05 + .05 * level)) * (.16 + .24 * level) * smoothstep(.1, 1.2, sum));

  // Glass again: a darker turn at the side, a lit rim, a soft window of light above and its echo below.
  c *= .55 + .45 * smoothstep(0., .55, ball);
  c += (stain * .5 + .12) * pow(e, 14.) * .9;
  float lamp = smoothstep(.62, .1, length((q - vec2(0., .60)) * vec2(.82, 1.9))) * smoothstep(.99, .8, e);
  c += lamp * .16;
  c += smoothstep(.1, 0., abs(e - .95)) * smoothstep(-.35, -1., q.y) * .16;

  c = mix(c, vec3(1., .16, .14) * (.16 + 1.25 * dot(c, vec3(.35, .45, .2))), heat * .88);
  c = clamp(c, 0., 1.);
  c = mix(c, vec3(dot(c, vec3(.3, .55, .15))) * .8 + .06, dim);

  // Its light on the air around it.
  vec3 air = mix(stain * .8 + .1, vec3(1., .2, .16), heat);
  float far = max(o, 0.), halo = (exp(-far / .05) * .34 + exp(-far / .14) * .24) * (.55 + .9 * level) * smoothstep(1., .78, d) * (1. - dim);
  halo *= mix(1., .7, day);
  float alpha = inside + halo * (1. - inside);
  gl_FragColor = vec4(c * inside + min(air, 1.) * halo * (1. - inside), alpha) * (1. - .35 * dim);
}`;

export const RIM = `
precision highp float;
uniform vec2 box;
uniform float t, level, heat, show, round, unit;

vec3 tone(float x) { // orange, pink, violet, blue and back, without a seam
  x = fract(x) * 5.;
  vec3 a = vec3(1., .62, .26), b = vec3(1., .38, .52), c = vec3(.80, .38, 1.), d = vec3(.36, .36, 1.), e = vec3(.24, .58, 1.);
  float k = smoothstep(0., 1., fract(x));
  return x < 1. ? mix(a, b, k) : x < 2. ? mix(b, c, k) : x < 3. ? mix(c, d, k) : x < 4. ? mix(d, e, k) : mix(e, a, k);
}

void main() {
  vec2 p = gl_FragCoord.xy / unit - box * .5, q = abs(p) - box * .5 + round;
  float o = -(length(max(q, 0.)) + min(max(q.x, q.y), 0.) - round); // from the edge inward
  if (o > 150.) { gl_FragColor = vec4(0.); return; }
  o = max(o, 0.);
  vec2 gap = box * .5 - abs(p); // the same, rounder and rounder inward, so that no crease runs from the corners
  float deep = mix(o, max(0., -34. * log(exp(-gap.x / 34.) + exp(-gap.y / 34.)) + 20.), smoothstep(4., 46., o));
  float a = atan(p.x / box.x, -p.y / box.y) / 6.28318; // 0 at the foot, half a turn at the crown
  float tau = 6.28318;
  // Broad swells travel round it, some with the light and some against it.
  float swell = .5 + .22 * sin(tau * (a * 2. - t * .21)) + .17 * sin(tau * (a * 3. + t * .16) + 1.) + .11 * sin(tau * (a * 5. - t * .33) + 2.);
  float wide = (.55 + .95 * swell) * (1. + 1.1 * level);
  // The light climbs from the foot up both sides and closes at the crown.
  float up = abs(a) * 2., lit = smoothstep(0., .22, show * 1.25 - up);
  float front = exp(-pow((show * 1.25 - .11 - up) * 9., 2.)) * (1. - smoothstep(.85, 1., show));
  float b = exp(-o / 2.4) * .9 + exp(-deep / (9. * wide)) * .72 + exp(-deep / (27. * wide)) * .46;
  b *= lit * (.74 + .28 * swell + .45 * level) + front * .6;
  vec3 c = tone(a - t * .13 + .10 * sin(tau * (a * 2. + t * .11)));
  c = mix(c, tone(a + .3 + t * .07), .35 * (1. - exp(-o / 14.))); // a second colour deeper in
  c = mix(c, vec3(1., .18, .14), heat);
  c = mix(c, vec3(1.), exp(-o / 3.) * .5);
  float alpha = clamp(b, 0., 1.) * smoothstep(150., 70., deep);
  gl_FragColor = vec4(c * alpha, alpha);
}`;

export interface Brush { set: (values: Record<string, number | [number, number]>) => void; paint: () => void; end: () => void }

/** A canvas filled by one shader; null when the browser has no WebGL. */
export function brush(canvas: HTMLCanvasElement, fragment: string): Brush | null {
  const g = canvas.getContext('webgl', { alpha: true, premultipliedAlpha: true, antialias: false, powerPreference: 'low-power' });
  if (!g) return null;
  const program = g.createProgram()!;
  for (const [kind, text] of [[g.VERTEX_SHADER, vertex], [g.FRAGMENT_SHADER, fragment]] as const) {
    const s = g.createShader(kind)!;
    g.shaderSource(s, text); g.compileShader(s); g.attachShader(program, s);
  }
  g.linkProgram(program);
  if (!g.getProgramParameter(program, g.LINK_STATUS)) return null;
  g.useProgram(program);
  g.bindBuffer(g.ARRAY_BUFFER, g.createBuffer());
  g.bufferData(g.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), g.STATIC_DRAW);
  const at = g.getAttribLocation(program, 'p');
  g.enableVertexAttribArray(at);
  g.vertexAttribPointer(at, 2, g.FLOAT, false, 0, 0);
  const places = new Map<string, WebGLUniformLocation | null>();
  const place = (n: string) => { if (!places.has(n)) places.set(n, g.getUniformLocation(program, n)); return places.get(n)!; };
  return {
    set: (values) => { for (const [n, v] of Object.entries(values)) if (typeof v === 'number') g.uniform1f(place(n), v); else g.uniform2f(place(n), v[0], v[1]); },
    paint: () => { g.viewport(0, 0, canvas.width, canvas.height); g.drawArrays(g.TRIANGLES, 0, 3); },
    end: () => g.getExtension('WEBGL_lose_context')?.loseContext(),
  };
}
