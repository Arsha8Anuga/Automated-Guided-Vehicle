import { computed, ref, watch } from 'vue'
import type { GlobalThemeOverrides } from 'naive-ui'

const theme = ref<'dark' | 'light'>(localStorage.getItem('agv_ui_theme') === 'light' ? 'light' : 'dark')
watch(theme, (value) => {
  document.documentElement.dataset.theme = value
  document.documentElement.classList.toggle('dark', value === 'dark')
  document.documentElement.style.colorScheme = value
  localStorage.setItem('agv_ui_theme', value)
}, { immediate: true })

export function useTheme() {
  const isDark = computed(() => theme.value === 'dark')
  const themeOverrides = computed<GlobalThemeOverrides>(() => ({
    common: {
      primaryColor: isDark.value ? '#6495ff' : '#3471ed',
      primaryColorHover: isDark.value ? '#8bb0ff' : '#568cf1',
      primaryColorPressed: '#255cd2', primaryColorSuppl: '#3471ed',
      bodyColor: isDark.value ? '#101113' : '#f3f5f9',
      cardColor: isDark.value ? '#191b20' : '#ffffff',
      modalColor: isDark.value ? '#1d2026' : '#ffffff',
      popoverColor: isDark.value ? '#22252c' : '#ffffff',
      tableColor: isDark.value ? '#191b20' : '#ffffff',
      inputColor: isDark.value ? '#14161a' : '#f7f8fb',
      textColorBase: isDark.value ? '#e8ebf2' : '#202734',
      textColor1: isDark.value ? '#edf0f7' : '#1b2330',
      textColor2: isDark.value ? '#b0b7c6' : '#536072',
      textColor3: isDark.value ? '#8993a4' : '#66758a',
      borderColor: isDark.value ? '#2b2e36' : '#e3e7ef',
      dividerColor: isDark.value ? '#2b2e36' : '#e3e7ef',
      hoverColor: isDark.value ? '#22262e' : '#f0f4fb',
      successColor: '#3cba99', warningColor: '#e7ac52', errorColor: '#ed737d',
      borderRadius: '10px', borderRadiusSmall: '7px', fontSize: '14px',
      fontFamily: 'Inter Variable, Inter, system-ui, sans-serif',
      fontFamilyMono: 'JetBrains Mono, monospace',
    },
    Card: { borderRadius: '16px', paddingMedium: '22px', titleFontSizeMedium: '15px', titleFontWeight: '600' },
    Button: { fontWeight: '500', borderRadiusMedium: '9px', heightMedium: '38px' },
    DataTable: { thColor: isDark.value ? '#1d2026' : '#f7f9fc', thFontWeight: '500', tdColorHover: isDark.value ? '#20242b' : '#f6f8fc', borderRadius: '12px' },
    Menu: { itemHeight: '46px', itemBorderRadius: '10px', itemTextColorActive: isDark.value ? '#9dbdff' : '#2761cf', itemColorActive: isDark.value ? '#23304a' : '#e9f0ff', itemColorActiveHover: isDark.value ? '#293a59' : '#e0eaff' },
  }))
  return { theme, isDark, themeOverrides, toggleTheme: () => { theme.value = isDark.value ? 'light' : 'dark' } }
}
