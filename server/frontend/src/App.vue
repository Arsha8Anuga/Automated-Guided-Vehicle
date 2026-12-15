<script setup lang="ts">
import { computed, h, onBeforeUnmount, onMounted, ref } from 'vue'
import { RouterView, useRoute, useRouter } from 'vue-router'
import { darkTheme, NAlert, NButton, NConfigProvider, NGlobalStyle, NMenu, NPopover, NSelect, NTag, NTooltip, type MenuOption } from 'naive-ui'
import { Motion, MotionConfig } from 'motion-v'
import { Activity, Box, ChevronRight, CircleHelp, Command, Cpu, Hexagon, LayoutDashboard, Moon, Radio, ShieldCheck, Sun, TerminalSquare, TriangleAlert, Wifi, WifiOff } from '@lucide/vue'
import { useWindowSize } from '@vueuse/core'
import LoginModal from './components/LoginModal.vue'
import { useTheme } from './composables/useTheme'
import { appStore, connectRealtimeWebSocket, ensureAuthenticatedDefault, setDataSource } from './services/api'

const route = useRoute()
const router = useRouter()
const { isDark, themeOverrides, toggleTheme } = useTheme()
const { width } = useWindowSize()
const now = ref(new Date())
let clockTimer: ReturnType<typeof setInterval> | undefined
const clock = computed(() => now.value.toLocaleTimeString('id-ID', { hour: '2-digit', minute: '2-digit', timeZone: 'Asia/Jakarta' }).replace('.', ':'))
const icon = (component: typeof Activity) => () => h(component, { size: 18, strokeWidth: 1.6 })
const menuOptions: MenuOption[] = [
  { label: 'Monitoring', key: '/scada', icon: icon(LayoutDashboard) },
  { label: 'Produksi MES', key: '/mes', icon: icon(Box) },
]
const toolOptions: MenuOption[] = [
  { label: 'Console AGV', key: '/scada#console', icon: icon(TerminalSquare) },
  { label: 'Alarm & kejadian', key: '/scada#alarms', icon: icon(TriangleAlert) },
]
const activeMenu = computed(() => route.path + route.hash)
const sourceOptions = [{ label: 'AGV nyata', value: 'real' }, { label: 'Simulasi Unity', value: 'sim' }]
const roleLabel = computed(() => ({ operator: 'Operator', engineer: 'Engineer', viewer: 'Viewer' })[appStore.role])
const usernameInitial = computed(() => (appStore.username || 'A').slice(0, 1).toUpperCase())
function navigate(key: string) { router.push(key) }
onMounted(async () => {
  clockTimer = setInterval(() => { now.value = new Date() }, 1000)
  await ensureAuthenticatedDefault()
  connectRealtimeWebSocket()
})
onBeforeUnmount(() => { if (clockTimer) clearInterval(clockTimer) })
</script>

<template>
  <NConfigProvider :theme="isDark ? darkTheme : null" :theme-overrides="themeOverrides">
    <NGlobalStyle />
    <MotionConfig reduced-motion="user">
      <div class="app-frame">
        <aside class="sidebar" aria-label="Navigasi utama">
          <a href="#" class="brand" aria-label="AGV workspace" @click.prevent="navigate('/scada')">
            <span class="brand-mark"><Hexagon :size="22" :stroke-width="1.6" /></span>
            <div class="brand-copy"><div class="brand-name">agv<span> / one</span></div><div class="brand-caption">OPERATIONS WORKSPACE</div></div>
          </a>
          <div class="nav-section eyebrow">Workspace</div>
          <NMenu :value="activeMenu" :options="menuOptions" :collapsed="width <= 1020" :collapsed-width="56" :collapsed-icon-size="20" @update:value="navigate" />
          <div class="nav-section eyebrow">Observabilitas</div>
          <NMenu :value="activeMenu" :options="toolOptions" :collapsed="width <= 1020" :collapsed-width="56" :collapsed-icon-size="20" @update:value="navigate" />
          <div class="sidebar-bottom">
            <div class="device-summary">
              <div class="eyebrow">Koneksi perangkat</div>
              <div class="device-line"><span><Radio :size="13" style="display:inline;margin-right:6px;vertical-align:middle" />HP Agent</span><span><i class="status-dot" :class="{ online: appStore.agv.conn?.hp === 'online' }" />{{ appStore.agv.conn?.hp === 'online' ? 'Online' : 'Offline' }}</span></div>
              <div class="device-line"><span><Cpu :size="13" style="display:inline;margin-right:6px;vertical-align:middle" />ESP32</span><span><i class="status-dot" :class="{ online: appStore.agv.conn?.esp === 'online' }" />{{ appStore.agv.conn?.esp === 'online' ? 'Online' : 'Offline' }}</span></div>
            </div>
            <div class="sidebar-foot"><ShieldCheck :size="17" /><span>Kelompok 1 <span class="muted">· Kontrak 1.2</span></span></div>
          </div>
        </aside>
        <div class="workspace">
          <header class="topbar">
            <div class="breadcrumb"><Command :size="16" /><span>Workspace</span><ChevronRight :size="12" /><b>{{ route.path === '/mes' ? 'Produksi MES' : 'Monitoring SCADA' }}</b></div>
            <div class="topbar-actions">
              <NPopover trigger="hover">
                <template #trigger><span class="clock-label connection-label"><component :is="appStore.wsConnected ? Wifi : WifiOff" :size="14" :class="appStore.wsConnected ? 'success' : 'muted'" />{{ appStore.wsConnected ? 'Server terhubung' : 'Server terputus' }}</span></template>
                <span>{{ appStore.wsConnected ? 'Aliran WebSocket aktif. Status perangkat ditampilkan terpisah.' : 'Menunggu koneksi ke server SCADA.' }}</span>
              </NPopover>
              <NSelect class="source-select" aria-label="Sumber data" :value="appStore.source" :options="sourceOptions" size="small" @update:value="setDataSource" />
              <NTooltip><template #trigger><NButton quaternary circle :aria-label="isDark ? 'Aktifkan light mode' : 'Aktifkan dark mode'" @click="toggleTheme"><template #icon><Sun v-if="isDark" :size="17" /><Moon v-else :size="17" /></template></NButton></template>{{ isDark ? 'Light mode' : 'Dark mode' }}</NTooltip>
              <NButton class="user-button" secondary @click="appStore.showLoginModal = true"><template #icon><span class="user-avatar">{{ usernameInitial }}</span></template><span class="account-name">{{ appStore.username || 'Masuk' }} <span class="muted" style="margin-left:5px;font-size:11px">{{ roleLabel }}</span></span></NButton>
            </div>
          </header>
          <main class="workspace-main">
            <nav class="mobile-navigation" aria-label="Halaman"><NButton :type="route.path === '/scada' ? 'primary' : 'default'" size="small" secondary @click="navigate('/scada')"><template #icon><Activity :size="15" /></template>SCADA</NButton><NButton :type="route.path === '/mes' ? 'primary' : 'default'" size="small" secondary @click="navigate('/mes')"><template #icon><Box :size="15" /></template>MES</NButton></nav>
            <NAlert v-if="appStore.source === 'sim'" class="simulation-banner" type="info" :bordered="false"><b>DATA SIMULASI</b><span style="margin-left:8px">Simulator Unity · Acuan teoretis · Terpisah dari AGV nyata</span></NAlert>
            <RouterView v-slot="{ Component }"><Motion :key="route.path" as="div" :initial="{ opacity: 0, y: 8 }" :animate="{ opacity: 1, y: 0 }" :transition="{ duration: 0.28 }"><component :is="Component" /></Motion></RouterView>
            <footer class="app-footer"><span>AGV / ONE <span style="margin:0 8px">·</span> SCADA &amp; Manufacturing Execution System</span><span class="mono">{{ clock }} WIB <span style="margin:0 8px">/</span> {{ appStore.source.toUpperCase() }}</span></footer>
          </main>
        </div>
        <Motion v-if="appStore.toastMessage" class="toast" :initial="{ opacity: 0, y: 12 }" :animate="{ opacity: 1, y: 0 }"><NAlert :type="appStore.toastType" closable @close="appStore.toastMessage = ''">{{ appStore.toastMessage }}</NAlert></Motion>
        <LoginModal />
      </div>
    </MotionConfig>
  </NConfigProvider>
</template>
