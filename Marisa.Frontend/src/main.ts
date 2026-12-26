import {createApp} from 'vue'
import {createRouter, createWebHistory} from 'vue-router'

import '@/assets/css/tailwind.css'
import '@/ExtensionMethods'

import App from '@/App.vue'
import NotFound from '@/components/NotFound.vue'

const routes = [
    {path: '/', component: NotFound},
    {path: '/help', component: () => import('@/components/help/Help.vue')},
    {path: '/maimai/best', component: () => import('@/components/maimai/BestScores.vue')},
    {path: '/maimai/b50-themes', component: () => import('@/components/maimai/B50ThemeGallery.vue')},
    {path: '/maimai/session-report', component: () => import('@/components/maimai/SessionReport.vue')},
    {path: '/maimai/group-rank', component: () => import('@/components/maimai/MaiGroupRank.vue')},
    {path: '/maimai/recommend', component: () => import('@/components/maimai/Recommend.vue')},
    {path: '/maimai/summary', component: () => import('@/components/maimai/Summary.vue')},
    {path: '/maimai/kadai', component: () => import('@/components/maimai/MaiKadai.vue')},
    {path: '/maimai/song', component: () => import('@/components/maimai/MaiSong.vue')},
    {path: '/maimai/song-score', component: () => import('@/components/maimai/MaiSongScore.vue')},
    {path: '/maimai/versus', component: () => import('@/components/maimai/MaiVersus.vue')},
    {path: '/maimai/versus-batch', component: () => import('@/components/maimai/MaiVersusBatch.vue')},
    {path: '/maimai/versus-multi', component: () => import('@/components/maimai/MaiVersusMulti.vue')},
    {path: '/maimai/versus-multi-batch', component: () => import('@/components/maimai/MaiVersusMultiBatch.vue')},
    {path: '/maimai/song-titles', component: () => import('@/components/maimai/MaiSongTitles.vue')},
    {path: '/maimai/difficulty-curve', component: () => import('@/components/maimai/MaiDifficultyCurve.vue')},
    {path: '/maimai/curve-rank', component: () => import('@/components/maimai/MaiCurveRank.vue')},
    {path: '/maimai/dan-course', component: () => import('@/components/maimai/MaiDanCourse.vue')},
    {path: '/maimai/value-analysis', component: () => import('@/components/maimai/MaiValueAnalysis.vue')},
    {path: '/maimai/year-summary', component: () => import('@/components/maimai/YearSummaryEditor.vue')},
    {path: '/maimai/year-summary-render', component: () => import('@/components/maimai/YearSummaryRender.vue')},
    {path: '/chunithm/versus', component: () => import('@/components/chunithm/ChuVersus.vue')},
    {path: '/chunithm/versus-batch', component: () => import('@/components/chunithm/ChuVersusBatch.vue')},
    {path: '/chunithm/versus-multi', component: () => import('@/components/chunithm/ChuVersusMulti.vue')},
    {path: '/chunithm/versus-multi-batch', component: () => import('@/components/chunithm/ChuVersusMultiBatch.vue')},
    {path: '/chunithm/best', component: () => import('@/components/chunithm/BestScores.vue')},
    {path: '/chunithm/summary', component: () => import('@/components/chunithm/Summary.vue')},
    {path: '/chunithm/overpower', component: () => import('@/components/chunithm/OverPowerAll.vue')},
    {path: '/chunithm/op-base', component: () => import('@/components/chunithm/op/OpBase.vue')},
    {path: '/chunithm/op-genre', component: () => import('@/components/chunithm/op/OpGenre.vue')},
    {path: '/chunithm/op-level', component: () => import('@/components/chunithm/op/OpLevel.vue')},
    {path: '/chunithm/op-version', component: () => import('@/components/chunithm/op/OpVersion.vue')},
    {path: '/chunithm/op-howto', component: () => import('@/components/chunithm/op/OpHowTo.vue')},
    {path: '/chunithm/preview', component: () => import('@/components/chunithm/Preview.vue')},
    {path: '/chunithm/song', component: () => import('@/components/chunithm/ChunithmSong.vue')},
    {path: '/chunithm/song-score', component: () => import('@/components/chunithm/ChuSongScore.vue')},
    {path: '/game/friberg', component: () => import('@/components/game/Friberg.vue')},
    {path: '/ongeki/song/:id', component: () => import('@/components/ongeki/OngekiSong.vue')},
    {path: '/osu/score', component: () => import('@/components/osu/OsuScore.vue')},
    {path: '/osu/recommend', component: () => import('@/components/osu/OsuRecommend.vue')},
    {path: '/osu/preview', component: () => import('@/components/osu/OsuPreview.vue')},
    {path: '/:catchAll(.*)', redirect: '/'}
]

const router = createRouter({
    history: createWebHistory(),
    routes,
})

const app = createApp(App)

app.config.globalProperties.$host = window.location.origin
app.use(router).mount('#app')
