<script setup lang="ts">
import { onMounted } from 'vue'
import { RouterLink, RouterView, useRoute } from 'vue-router'
import LoginModal from './components/LoginModal.vue'
import {
  appStore,
  connectRealtimeWebSocket,
  ensureAuthenticatedDefault,
  setDataSource,
} from './services/api'

const route = useRoute()

onMounted(async () => {
  // /ws mewajibkan token JWT: autentikasi dulu, baru sambungkan WebSocket
  await ensureAuthenticatedDefault()
  connectRealtimeWebSocket()
})
</script>

<template>
  <div class="min-h-screen bg-slate-950 text-slate-100 flex flex-col">
    <!-- Top Navigation Bar -->
    <header class="sticky top-0 z-40 border-b border-slate-800 bg-slate-900/95 backdrop-blur">
      <div class="mx-auto flex max-w-[1600px] flex-wrap items-center justify-between gap-3 px-4 py-3">
        <!-- Brand & Navigasi Halaman -->
        <div class="flex items-center gap-6">
          <div class="flex items-center gap-2.5">
            <div class="flex h-8 w-8 items-center justify-center rounded-lg bg-emerald-600 font-extrabold text-white shadow">
              AGV
            </div>
            <div>
              <h1 class="text-sm font-extrabold tracking-tight text-white">
                AGV KELOMPOK 1 — SCADA &amp; MES
              </h1>
              <p class="text-[11px] text-slate-400">
                Single WebSocket (`/ws`) + REST API JWT · Grid 3×3
              </p>
            </div>
          </div>

          <nav class="flex items-center gap-1.5 rounded-lg border border-slate-800 bg-slate-950 p-1">
            <RouterLink
              to="/scada"
              class="rounded-md px-3.5 py-1.5 text-xs font-bold transition"
              :class="
                route.path.startsWith('/scada')
                  ? 'bg-emerald-600 text-white shadow'
                  : 'text-slate-400 hover:text-white'
              "
            >
              📡 SCADA Supervisi (/scada)
            </RouterLink>
            <RouterLink
              to="/mes"
              class="rounded-md px-3.5 py-1.5 text-xs font-bold transition"
              :class="
                route.path.startsWith('/mes')
                  ? 'bg-sky-600 text-white shadow'
                  : 'text-slate-400 hover:text-white'
              "
            >
              🏭 MES &amp; KPI OEE (/mes)
            </RouterLink>
          </nav>
        </div>

        <!-- Status WebSocket, Ringkasan State AGV, & Akun RBAC -->
        <div class="flex flex-wrap items-center gap-2.5 text-xs">
          <!-- Status WebSocket /ws -->
          <span
            class="flex items-center gap-1.5 rounded-full px-2.5 py-1 font-semibold"
            :class="
              appStore.wsConnected
                ? 'bg-emerald-950/90 text-emerald-300 border border-emerald-700/70'
                : 'bg-rose-950/90 text-rose-300 border border-rose-700/70'
            "
          >
            <span
              class="h-2 w-2 rounded-full"
              :class="appStore.wsConnected ? 'bg-emerald-400 animate-ping' : 'bg-rose-400'"
            ></span>
            WS: {{ appStore.wsConnected ? 'CONNECTED' : 'RECONNECTING' }}
          </span>

          <!-- Pilihan Sumber Data: AGV nyata / simulator Unity (berlaku untuk SCADA & MES) -->
          <div class="flex items-center gap-1 rounded-lg border border-slate-800 bg-slate-950 p-1">
            <button
              type="button"
              class="rounded-md px-2.5 py-1 font-bold transition"
              :class="appStore.source === 'real' ? 'bg-emerald-600 text-white shadow' : 'text-slate-400 hover:text-white'"
              @click="setDataSource('real')"
            >
              AGV Nyata
            </button>
            <button
              type="button"
              class="rounded-md px-2.5 py-1 font-bold transition"
              :class="appStore.source === 'sim' ? 'bg-fuchsia-600 text-white shadow' : 'text-slate-400 hover:text-white'"
              @click="setDataSource('sim')"
            >
              Simulasi
            </button>
          </div>

          <!-- Ringkasan State AGV -->
          <span class="rounded-lg border border-slate-800 bg-slate-950 px-2.5 py-1 text-slate-300">
            AGV-1: <b class="text-cyan-400">{{ appStore.agv.state }}</b>
            ({{ appStore.agv.mode === 'UNKNOWN' ? 'mode belum diketahui' : appStore.agv.mode }})
          </span>

          <!-- Tombol Akun Uji & Ganti Peran RBAC -->
          <button
            type="button"
            class="flex items-center gap-2 rounded-lg border border-slate-700 bg-slate-800 px-3 py-1.5 text-xs font-semibold text-white transition hover:border-emerald-500 hover:bg-slate-700"
            @click="appStore.showLoginModal = true"
          >
            <span>👤 {{ appStore.username || 'Belum Login' }}</span>
            <span
              class="rounded px-1.5 py-0.5 text-[10px] font-bold uppercase"
              :class="{
                'bg-sky-950 text-sky-300': appStore.role === 'viewer',
                'bg-emerald-950 text-emerald-300': appStore.role === 'operator',
                'bg-amber-950 text-amber-300': appStore.role === 'engineer',
              }"
            >
              {{ appStore.role }}
            </span>
            <span class="text-[10px] text-slate-400">▼ Ganti Peran</span>
          </button>
        </div>
      </div>
    </header>

    <!-- Label jelas saat data yang ditampilkan berasal dari simulator (kontrak v1.1) -->
    <div
      v-if="appStore.source === 'sim'"
      class="border-b-2 border-fuchsia-500 bg-fuchsia-950 px-4 py-1.5 text-center text-xs font-extrabold uppercase tracking-widest text-fuchsia-200"
    >
      DATA SIMULASI — sumber: simulator Unity (acuan teoretis tanpa noise), bukan AGV nyata
    </div>

    <!-- Toast Feedback -->
    <div
      v-if="appStore.toastMessage"
      class="fixed bottom-5 right-5 z-50 rounded-xl px-4 py-3 text-xs font-bold shadow-2xl border transition"
      :class="{
        'bg-emerald-950/95 text-emerald-200 border-emerald-600': appStore.toastType === 'success',
        'bg-rose-950/95 text-rose-200 border-rose-600': appStore.toastType === 'error',
        'bg-slate-900/95 text-slate-200 border-slate-700': appStore.toastType === 'info',
      }"
    >
      {{ appStore.toastMessage }}
    </div>

    <!-- Konten Utama -->
    <main class="mx-auto w-full max-w-[1600px] flex-1 p-4">
      <RouterView />
    </main>

    <!-- Modal Login & Ganti Peran RBAC -->
    <LoginModal />
  </div>
</template>
