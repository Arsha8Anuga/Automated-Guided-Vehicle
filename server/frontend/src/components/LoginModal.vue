<script setup lang="ts">
import { ref } from 'vue'
import { appStore, loginUser } from '../services/api'

const username = ref('operator1')
const password = ref('operator123')
const loading = ref(false)
const errorMsg = ref('')

async function handleSubmit() {
  loading.value = true
  errorMsg.value = ''
  try {
    await loginUser(username.value, password.value)
  } catch (err: unknown) {
    errorMsg.value = err instanceof Error ? err.message : 'Gagal login'
  } finally {
    loading.value = false
  }
}

async function quickLogin(user: string, pass: string) {
  username.value = user
  password.value = pass
  await handleSubmit()
}
</script>

<template>
  <div
    v-if="appStore.showLoginModal"
    class="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/80 backdrop-blur-sm p-4"
  >
    <div class="w-full max-w-md rounded-xl border border-slate-700 bg-slate-900 p-6 shadow-2xl">
      <div class="flex items-center justify-between border-b border-slate-800 pb-3">
        <div>
          <h2 class="text-lg font-bold text-white">Autentikasi SCADA &amp; MES</h2>
          <p class="text-xs text-slate-400">Pilih peran uji (RBAC) atau masuk dengan kredensial</p>
        </div>
        <button
          v-if="appStore.token"
          type="button"
          class="rounded-lg px-2.5 py-1 text-xs text-slate-400 hover:bg-slate-800 hover:text-white"
          @click="appStore.showLoginModal = false"
        >
          Tutup ✕
        </button>
      </div>

      <!-- Tombol Isi Cepat 3 Akun Uji RBAC -->
      <div class="mt-4">
        <p class="mb-2 text-xs font-semibold uppercase tracking-wider text-slate-400">
          Login Cepat Akun Uji (Bagian 8 RBAC)
        </p>
        <div class="grid grid-cols-3 gap-2">
          <button
            type="button"
            class="flex flex-col items-center rounded-lg border border-slate-700 bg-slate-800/80 p-2.5 text-center transition hover:border-sky-500 hover:bg-slate-800"
            @click="quickLogin('viewer1', 'viewer123')"
          >
            <span class="text-xs font-bold text-sky-400">viewer1</span>
            <span class="mt-0.5 text-[10px] text-slate-400">Read-Only</span>
          </button>

          <button
            type="button"
            class="flex flex-col items-center rounded-lg border border-emerald-600/60 bg-emerald-950/30 p-2.5 text-center transition hover:border-emerald-400 hover:bg-emerald-950/60"
            @click="quickLogin('operator1', 'operator123')"
          >
            <span class="text-xs font-bold text-emerald-400">operator1</span>
            <span class="mt-0.5 text-[10px] text-slate-300">Kontrol &amp; WO</span>
          </button>

          <button
            type="button"
            class="flex flex-col items-center rounded-lg border border-amber-600/60 bg-amber-950/30 p-2.5 text-center transition hover:border-amber-400 hover:bg-amber-950/60"
            @click="quickLogin('engineer1', 'engineer123')"
          >
            <span class="text-xs font-bold text-amber-400">engineer1</span>
            <span class="mt-0.5 text-[10px] text-slate-300">Full + Safety</span>
          </button>
        </div>
      </div>

      <form class="mt-5 space-y-3" @submit.prevent="handleSubmit">
        <div>
          <label class="block text-xs font-medium text-slate-300">Username</label>
          <input
            v-model="username"
            type="text"
            required
            class="mt-1 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-white focus:border-emerald-500 focus:outline-none"
          />
        </div>
        <div>
          <label class="block text-xs font-medium text-slate-300">Password</label>
          <input
            v-model="password"
            type="password"
            required
            class="mt-1 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-white focus:border-emerald-500 focus:outline-none"
          />
        </div>

        <p v-if="errorMsg" class="rounded-lg bg-rose-950/70 px-3 py-2 text-xs text-rose-300 border border-rose-700">
          {{ errorMsg }}
        </p>

        <button
          type="submit"
          :disabled="loading"
          class="w-full rounded-lg bg-emerald-600 px-4 py-2.5 text-sm font-semibold text-white transition hover:bg-emerald-500 disabled:opacity-50"
        >
          {{ loading ? 'Memproses...' : 'Masuk (JWT Login)' }}
        </button>
      </form>
    </div>
  </div>
</template>
