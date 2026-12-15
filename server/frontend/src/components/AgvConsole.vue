<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { NButton, NCard, NInput, NSelect, NSwitch, NTag, NTooltip } from 'naive-ui'
import { Download, Pause, Play, Search, TerminalSquare, Trash2 } from '@lucide/vue'
import { Terminal, type ITheme } from '@xterm/xterm'
import { FitAddon } from '@xterm/addon-fit'
import '@xterm/xterm/css/xterm.css'
import { appStore } from '../services/api'
import { MAX_LOG_ENTRIES, clearAgvLogs, cleanLogText, observability, type AgvLogEntry } from '../services/observability'
import { useTheme } from '../composables/useTheme'

const { isDark } = useTheme()
const host = ref<HTMLElement>()
const query = ref('')
const level = ref('ALL')
const paused = ref(false)
const autoScroll = ref(true)
const rawPayload = ref(false)
const frozenLogs = ref<AgvLogEntry[]>([])
let terminal: Terminal | undefined
let fitter: FitAddon | undefined
let observer: ResizeObserver | undefined
let disposed = false
let lastRenderedId = 0
let showingPlaceholder = false
const allLogs = computed(() => observability.logs[appStore.source])
const filteredLogs = computed(() => (paused.value ? frozenLogs.value : allLogs.value).filter(entry =>
  (level.value === 'ALL' || entry.level === level.value) && (!query.value || `${entry.message} ${entry.origin} ${entry.channel} ${JSON.stringify(entry.payload || '')}`.toLowerCase().includes(query.value.toLowerCase()))))
const levels = [{ label: 'Semua level', value: 'ALL' }, ...['INFO', 'WARN', 'ERROR', 'DEBUG'].map(value => ({ label: value, value }))]
const colors = { DEBUG: '\x1b[90m', INFO: '\x1b[36m', WARN: '\x1b[33m', ERROR: '\x1b[31m' }
const terminalTheme = computed<ITheme>(() => isDark.value ? {
  background: '#11151b', foreground: '#b9c5d8', selectionBackground: '#344b72', cursor: '#11151b',
  black: '#657189', blue: '#78a3ff', cyan: '#6dc6de', green: '#55c4a5', red: '#f0838c', yellow: '#e7b568', brightBlack: '#8998ae',
} : { background: '#f7f9fc', foreground: '#33435b', selectionBackground: '#cdddf5', cursor: '#f7f9fc', cyan: '#196a95', red: '#bd344e', yellow: '#936011', brightBlack: '#66758a' })

function line(entry: AgvLogEntry) {
  const time = new Date(entry.ts).toLocaleTimeString('id-ID', { hour12: false, timeZone: 'Asia/Jakarta' }).replace(/\./g, ':')
  return `\x1b[90m${time}\x1b[0m  ${colors[entry.level]}${entry.level.padEnd(5)}\x1b[0m \x1b[34m${entry.origin.padEnd(6)}\x1b[0m ${cleanLogText(entry.message)}${rawPayload.value && entry.payload ? `\r\n           \x1b[90m${cleanLogText(JSON.stringify(entry.payload))}\x1b[0m` : ''}\r\n`
}
function render(reset = false) {
  if (!terminal) return
  const scrollLine = terminal.buffer.active.viewportY
  if (showingPlaceholder && filteredLogs.value.length) { reset = true; showingPlaceholder = false }
  if (reset || (lastRenderedId && filteredLogs.value.length && !filteredLogs.value.some(entry => entry.id === lastRenderedId))) {
    terminal.reset()
    lastRenderedId = 0
  }
  const pending = filteredLogs.value.filter(entry => entry.id > lastRenderedId)
  if (pending.length) {
    terminal.write(pending.map(line).join(''), () => {
      if (autoScroll.value) terminal?.scrollToBottom()
      else terminal?.scrollToLine(scrollLine)
    })
    lastRenderedId = pending[pending.length - 1].id
  } else if (!filteredLogs.value.length && reset) {
    showingPlaceholder = true
    terminal.writeln('\x1b[90mAGV / ONE · Console observasi\x1b[0m')
    terminal.writeln('')
    terminal.writeln(`\x1b[90m${query.value || level.value !== 'ALL' ? 'Tidak ada log yang cocok dengan filter.' : 'Menunggu log AGV dari koneksi WebSocket…'}\x1b[0m`)
    terminal.writeln('\x1b[90mEvent, alarm, status, dan command ack akan tampil di sini.\x1b[0m')
  }
}
function togglePause() {
  if (!paused.value) frozenLogs.value = [...allLogs.value]
  paused.value = !paused.value
  render(true)
}
function exportLogs() {
  const text = filteredLogs.value.map(entry => JSON.stringify(entry)).join('\n')
  const url = URL.createObjectURL(new Blob([text], { type: 'application/x-ndjson' }))
  const anchor = document.createElement('a')
  anchor.href = url
  anchor.download = `agv-${appStore.source}-${new Date().toISOString().replace(/[:.]/g, '-')}.ndjson`
  anchor.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}
function clear() { clearAgvLogs(appStore.source); frozenLogs.value = []; render(true) }
watch(() => allLogs.value[allLogs.value.length - 1]?.id, () => { if (!paused.value) render() })
watch([query, level, rawPayload], () => render(true))
watch(autoScroll, value => { if (value) terminal?.scrollToBottom() })
watch(() => appStore.source, async () => { paused.value = false; frozenLogs.value = []; await nextTick(); render(true) })
watch(isDark, () => { if (terminal) terminal.options.theme = terminalTheme.value })
onMounted(async () => {
  if (!host.value) return
  await document.fonts.ready
  if (disposed || !host.value) return
  terminal = new Terminal({ theme: terminalTheme.value, fontFamily: 'JetBrains Mono, monospace', fontSize: 12, lineHeight: 1.7, cursorBlink: false, cursorInactiveStyle: 'none', disableStdin: true, convertEol: true, scrollback: 3000, allowProposedApi: false })
  fitter = new FitAddon()
  terminal.loadAddon(fitter)
  terminal.open(host.value)
  const fit = () => { if (host.value?.clientWidth && host.value?.clientHeight) fitter?.fit() }
  observer = new ResizeObserver(fit)
  observer.observe(host.value)
  fit()
  render(true)
})
onBeforeUnmount(() => { disposed = true; observer?.disconnect(); terminal?.dispose() })
</script>

<template>
  <NCard id="console" class="panel console-card section-gap" :bordered="true">
    <template #header><div class="panel-title"><TerminalSquare :size="17" />Console AGV<NTag :type="paused ? 'warning' : appStore.wsConnected ? 'success' : 'default'" size="small" :bordered="false" round>{{ paused ? 'Tampilan dijeda' : appStore.wsConnected ? 'Live' : 'Offline' }}</NTag></div></template>
    <template #header-extra><span class="eyebrow">{{ appStore.source === 'sim' ? 'SIMULASI' : 'AGV NYATA' }} / READ ONLY</span></template>
    <div class="console-toolbar">
      <div class="console-filters"><NInput v-model:value="query" class="console-search" size="small" placeholder="Cari pesan, event, atau perangkat" clearable aria-label="Cari log"><template #prefix><Search :size="14" /></template></NInput><NSelect v-model:value="level" class="console-level" size="small" :options="levels" aria-label="Filter level log" /></div>
      <div class="console-actions"><NTooltip><template #trigger><NSwitch v-model:value="rawPayload" size="small" aria-label="Tampilkan payload JSON" /></template>Tampilkan payload JSON</NTooltip><NButton size="small" quaternary :type="paused ? 'warning' : 'default'" @click="togglePause"><template #icon><Play v-if="paused" :size="14" /><Pause v-else :size="14" /></template>{{ paused ? 'Lanjutkan' : 'Jeda' }}</NButton><NButton size="small" quaternary :disabled="!filteredLogs.length" @click="exportLogs"><template #icon><Download :size="14" /></template>Unduh</NButton><NTooltip><template #trigger><NButton size="small" quaternary aria-label="Bersihkan log sesi ini" @click="clear"><template #icon><Trash2 :size="14" /></template></NButton></template>Bersihkan tampilan sesi ini</NTooltip></div>
    </div>
    <div class="console-frame"><div ref="host" class="console-screen" role="region" aria-label="Terminal log AGV, tampilan baca saja" /></div>
    <div class="console-footer"><span>{{ filteredLogs.length }} baris · Buffer {{ allLogs.length }}/{{ MAX_LOG_ENTRIES }} · Log sejak sesi browser dibuka</span><span style="display:flex;align-items:center;gap:8px"><NSwitch v-model:value="autoScroll" size="small" aria-label="Auto-scroll console" />Auto-scroll</span></div>
  </NCard>
</template>
