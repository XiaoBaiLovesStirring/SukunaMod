#version 150

uniform vec4 ColorModulator;
in vec2 uv;
in vec4 parameters;
out vec4 fragColor;

void main() {
    float age = parameters.r;
    float mode = floor(parameters.g * 8.0 + 0.5);
    float seed = parameters.b * 19.0;
    vec2 p = uv * 2.0 - 1.0;
    if (mode >= 4.0) {
        float t = age * 6.283185;
        float wave = sin(p.x*17.0-t*3.0+seed)*.12 + sin(p.x*37.0+t*2.0)*.055;
        float envelope = pow(max(0.0,1.0-abs(p.x)),.5);
        float flame = abs(p.y-wave*envelope);
        float core = exp(-flame*22.0/max(.1,envelope));
        float tongue = exp(-flame*5.0/max(.1,envelope))*(.7+.3*sin(p.x*29.0-t*4.0+seed));
        vec3 rgb = vec3(1.0,.18,.012)*tongue + vec3(1.0,.77,.22)*core;
        float alpha = max(core,tongue*.85)*envelope;
        if(mode==5.0){
            float radius=length(p);float ripple=sin(atan(p.y,p.x)*12.0+t*2.0)*.025+sin(radius*35.0-t*3.0)*.02;
            alpha=(1.0-smoothstep(.78,.99,radius+ripple))*.95;
            rgb=vec3(.012,.009,.025)+vec3(.12,.035,.17)*pow(max(0.0,sin(radius*28.0-t*2.0)),12.0)*.4;
        }
        if(mode==6.0){rgb=vec3(.06,.42,1.0)*tongue+vec3(.82,.96,1.0)*core; alpha=max(core,tongue*.9)*envelope;}
        if(mode==7.0){float d=abs(length(p)-(.12+age*.85));alpha=exp(-d*65.0)*(1.0-age);rgb=vec3(.85,.93,1.0);}
        if(alpha<.004)discard;fragColor=vec4(rgb,alpha)*ColorModulator;return;
    }
    float taper = pow(max(0.0, 1.0 - abs(p.x)), 0.62);
    float open = smoothstep(0.0, 0.07, age);
    float close = 1.0 - smoothstep(0.58, 1.0, age);
    float bend = 0.025 * sin(p.x * 8.0 + seed) * taper;
    float y = p.y - bend;
    float width = (mode == 2.0 ? 0.20 : 0.26) * taper * (0.35 + 0.65 * open) * close;
    float d = abs(y) - width;
    float aa = max(fwidth(d) * 0.8, 0.0015);
    float body = 1.0 - smoothstep(-aa, aa, d);
    float edge = 1.0 - smoothstep(aa, aa * 2.5 + 0.015 * taper, abs(d));
    float halo = exp(-max(d, 0.0) * 22.0) * (1.0 - body) * taper;
    float filament = exp(-abs(y + width * 0.35) / max(aa, 0.006)) * 0.48 * body;
    float ripple = 0.98 + 0.02 * sin(p.x * 92.0 - age * 28.0 + seed);
    vec3 rim = mix(vec3(1.0, 0.93, 0.89), vec3(0.75, 0.92, 1.0), step(1.5, mode));
    vec3 rgb = vec3(0.017, 0.009, 0.027);
    rgb = mix(rgb, rim, max(edge, filament) * ripple);
    rgb += halo * vec3(0.36, 0.12, 0.22) * 0.55;
    if (mode == 2.0) {
        float red = exp(-abs(y - width - 0.045 * taper) / max(aa, 0.012));
        float cyan = exp(-abs(y + width + 0.045 * taper) / max(aa, 0.012));
        rgb += vec3(0.9, 0.06, 0.13) * red * 0.55;
        rgb += vec3(0.04, 0.65, 0.85) * cyan * 0.55;
    }
    float sweep = 1.0 - smoothstep(-1.0 + age * 32.0, -0.7 + age * 32.0, p.x);
    float alpha = max(body, max(edge, halo * 0.24)) * close * sweep;
    alpha *= smoothstep(0.0, 0.012, taper) * parameters.a;
    if (alpha < 0.004) discard;
    fragColor = vec4(rgb, alpha) * ColorModulator;
}
