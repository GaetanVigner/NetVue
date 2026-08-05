import { createRouter, createWebHashHistory } from 'vue-router'
import HomeView from '../views/HomeView.vue'

// Hash-based history, deliberately: NetVueTemplate.Demo.App/Program.cs loads
// "{baseUrl}/index.html" (not "/"), and PhotinoServer's static file server
// has no SPA-fallback middleware, so path-based history (createWebHistory)
// would never match any route other than by accident — confirmed by
// testing, this silently rendered a blank <RouterView> with no error at
// all. Hash history sidesteps needing server-side rewrite support entirely,
// which fits a simple static file server. There's no URL bar in the Photino
// window for a user to notice the "#" anyway.
const router = createRouter({
  history: createWebHashHistory(),
  routes: [
    {
      path: '/',
      name: 'home',
      component: HomeView,
    },
  ],
})

export default router
