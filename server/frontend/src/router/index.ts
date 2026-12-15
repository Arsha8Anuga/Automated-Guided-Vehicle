import { createRouter, createWebHistory } from 'vue-router'
const ScadaView = () => import('../views/ScadaView.vue')
const MesView = () => import('../views/MesView.vue')

const router = createRouter({
  history: createWebHistory(),
  scrollBehavior(to, from, savedPosition) {
    if (savedPosition) return savedPosition
    if (to.hash) return { el: to.hash, top: 20 }
    if (to.path !== from.path || (from.hash && !to.hash)) return { top: 0 }
  },
  routes: [
    {
      path: '/',
      redirect: '/scada',
    },
    {
      path: '/scada',
      name: 'scada',
      component: ScadaView,
    },
    {
      path: '/mes',
      name: 'mes',
      component: MesView,
    },
  ],
})

export default router
