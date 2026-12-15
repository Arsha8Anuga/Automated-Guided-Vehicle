// Verifikasi UI diagnostik menggunakan JavaScript dashboard yang dimuat server pengujian.
"use strict";

const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

class Element {
  constructor() { this.children = []; this.textContent = ""; this.value = ""; }
  append(...nodes) { this.children.push(...nodes); }
  replaceChildren(...nodes) { this.children = nodes; }
  addEventListener() {}
  setAttribute() {}
  text() { return [this.textContent, ...this.children.map(child => child.text())].join(" "); }
}

const elements = new Map();
const document = new Element();
document.createElement = () => new Element();
document.getElementById = id => {
  if (!elements.has(id)) elements.set(id, new Element());
  return elements.get(id);
};
const html = fs.readFileSync(path.join(__dirname,"../dashboard.html"),"utf8");
const match = html.match(/<script>([\s\S]*?)<\/script>/);
assert.ok(match);
const source = match[1].replace(/\n  refresh\(\);\n  setInterval\(refresh,1000\);/, "");
assert.notEqual(source, match[1]);
const context = vm.createContext({document, window:new Element(), setInterval() {},
  sessionStorage:{getItem:() => null}});
vm.runInContext(source + "\nglobalThis.renderFixture = value => { state = value; renderSensors(); renderDrive(); };", context);

const fixture = {
  drive:{status:"READY"},
  devices:{
    hp:{online:true,telemetry:{}},
    esp32:{online:true,age_s:0.1,telemetry:{
      f401:{uart_started:true,age_ms:50,valid_frames:1,bad_frames:0,data:{
        diag_only:true, ir_raw:[100,200,300], sensor_diag:{
          ir_cal_input:3,ir_cal_mask:1,detail:{ir_permille:[0,null,null]}
        }, i2c_diag:{ina_ch:[5,0],ina41:"partial",ina42:"channels_disabled"},
        ina3221_0x41_v:[0,null,null],ina3221_0x41_ma:[0,null,null]
      }},
      f103:{uart_started:true,age_ms:60,valid_frames:2,bad_frames:0,data:{
        load_status:"no_ready",ultrasonic_status:"echo_timeout",sensor_diag:{hx_health:"stale"}
      }}
    }}
  }
};

document.getElementById("esp-source").value = "esp32";
const render = () => {
  context.renderFixture(fixture);
  return document.getElementById("sensors").text();
};
let content = render();
assert.match(content, /FRAME VALID/);
assert.match(content, /Gerak dikunci|gerak terkunci/);
assert.equal(document.getElementById("drive-arm").disabled, true);
assert.match(content, /100 · 0 ‰/);
assert.match(content, /Invalid · kontras kurang/);
assert.match(content, /Status INA3221 0x41 CH1–3 OK \/ Dinonaktifkan \/ Invalid/);
assert.match(content, /Waktu tunggu ECHO habis/);
assert.match(content, /Status load cell Kedaluwarsa/);

fixture.devices.esp32.telemetry.f401.data.sensor_diag.ir_cal_input = 1;
assert.match(render(), /Belum dikalibrasi/);
fixture.devices.esp32.telemetry.f401.age_ms = 2950;
content = render();
assert.match(content, /DATA KEDALUWARSA/);
assert.doesNotMatch(content, /100 · 0 ‰/);
fixture.devices.esp32.telemetry.f401 = {uart_started:true,age_ms:null,bad_frames:1,data:null};
assert.match(render(), /UART INVALID/);
fixture.devices.esp32.telemetry.f401.bad_frames = 0;
assert.match(render(), /MENUNGGU FRAME/);
fixture.devices.esp32.online = false;
content = render();
assert.match(content, /GATEWAY OFFLINE/);
assert.match(content, /DATA KEDALUWARSA/);
assert.doesNotMatch(content, /Waktu tunggu ECHO habis/);
console.log("Dashboard diagnostik: semua fixture lulus.");
