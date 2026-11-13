import { createRouter, createWebHistory } from 'vue-router'
import ScadaView from '../views/ScadaView.vue'
import MesView from '../views/MesView.vue'

const router = createRouter({
  history: createWebHistory(),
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
