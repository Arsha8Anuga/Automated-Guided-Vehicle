<script setup lang="ts">
import { ref } from 'vue'
import { NAlert, NButton, NForm, NFormItem, NInput, NModal } from 'naive-ui'
import { LockKeyhole } from '@lucide/vue'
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
  <NModal v-model:show="appStore.showLoginModal" preset="card" title="Masuk ke workspace" :style="{ width: '440px', maxWidth: 'calc(100vw - 32px)' }" :closable="!!appStore.token" :mask-closable="!!appStore.token" :close-on-esc="!!appStore.token">
    <p class="secondary" style="font-size:13px;margin:0">Akses kontrol sesuai peran akunmu.</p>
    <div class="login-roles"><NButton v-for="account in ['viewer', 'operator', 'engineer']" :key="account" secondary :loading="loading" @click="quickLogin(account + '1', account + '123')">{{ account }}</NButton></div>
    <NForm @submit.prevent="handleSubmit">
      <NFormItem label="Username"><NInput v-model:value="username" autofocus autocomplete="username" placeholder="Username" /></NFormItem>
      <NFormItem label="Password"><NInput v-model:value="password" type="password" show-password-on="click" autocomplete="current-password" placeholder="Password" /></NFormItem>
      <NAlert v-if="errorMsg" type="error" style="margin-bottom:18px">{{ errorMsg }}</NAlert>
      <NButton attr-type="submit" type="primary" block :loading="loading" :disabled="!username || !password"><template #icon><LockKeyhole :size="16" /></template>Masuk</NButton>
    </NForm>
    <p class="muted" style="font-size:11px;margin-top:18px">Akun cepat adalah akun uji yang disediakan server proyek.</p>
  </NModal>
</template>
