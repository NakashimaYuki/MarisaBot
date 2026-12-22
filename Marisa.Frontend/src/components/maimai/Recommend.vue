<template>
    <MaiCardShell
        v-if="data"
        class="mai-recommend"
        :bg-key="bgKey"
        :accent="accent"
        :width="900"
        :background="cardBg"
        pad-bottom="pb-9"
    >
        <header class="flex items-end justify-between gap-6">
            <div class="min-w-0">
                <div class="flex items-baseline gap-4">
                    <h1 class="page-title">{{ isPlan ? '推分计划' : '推分推荐' }}</h1>
                    <span class="page-title-en">{{ isPlan ? 'RATING PLAN' : 'RATING GUIDE' }}</span>
                </div>
                <div class="player-line mt-2.5"><span>PLAYER</span>{{ data.Nickname }}</div>
            </div>
            <div class="rating-block shrink-0">
                <div class="rating-label">DX RATING</div>
                <div class="flex items-baseline justify-end gap-3">
                    <span class="rating-current">{{ data.CurrentRating }}</span>
                    <template v-if="isPlan">
                        <span class="rating-arrow">→</span>
                        <span class="rating-target">{{ data.ProjectedRating }}</span>
                    </template>
                </div>
                <div v-if="isPlan" class="rating-goal mt-1">目标 {{ data.TargetRating }}</div>
            </div>
        </header>

        <div class="header-rule mt-6"></div>
        <div v-if="!isPlan" class="quick-note mt-3.5">以下推荐相互独立，可任选其中一项作为目标。</div>

        <section v-if="oldItems.length" class="mt-6">
            <div class="section-head">
                <span class="section-chip old-chip">B35</span>
                <span class="section-name">OLD</span>
                <div class="section-rule"></div>
                <span class="section-count">{{ sectionCount(oldItems.length) }}</span>
            </div>
            <div class="recommend-list mt-3.5">
                <RecommendCard
                    v-for="item in oldItems"
                    :key="item.SongId + '-' + item.LevelIndex"
                    :item="item"
                    :show-step="isPlan"
                />
            </div>
        </section>

        <section v-if="newItems.length" class="mt-7">
            <div class="section-head">
                <span class="section-chip new-chip-section">B15</span>
                <span class="section-name">NEW</span>
                <div class="section-rule"></div>
                <span class="section-count">{{ sectionCount(newItems.length) }}</span>
            </div>
            <div class="recommend-list mt-3.5">
                <RecommendCard
                    v-for="item in newItems"
                    :key="item.SongId + '-' + item.LevelIndex"
                    :item="item"
                    :show-step="isPlan"
                />
            </div>
        </section>

        <footer class="mt-7 flex items-baseline justify-between gap-6">
            <div class="foot-note min-w-0 whitespace-nowrap">拟合难度数据来源：水鱼查分器</div>
            <span class="footer-text shrink-0">MARISA BOT · RATING GUIDE</span>
        </footer>
    </MaiCardShell>

    <div v-else-if="loaded" class="mai-card w-[900px] px-12 py-10 antialiased">
        <div class="text-[26px] font-bold">推分数据加载失败</div>
    </div>
</template>

<script setup lang="ts">
import {computed, nextTick, ref} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {context_get} from '@/GlobalVars'
import {DIFF_COLORS, bgKeyOf, coverSrcOf, tallCardBackground} from '@/components/maimai/utils/song_card'
import type {RecommendationCardData} from '@/components/maimai/utils/recommend_t'
import MaiCardShell from '@/components/maimai/MaiCardShell.vue'
import RecommendCard from '@/components/maimai/partial/RecommendCard.vue'

const DEMO_PLAN: RecommendationCardData = {
    Mode: 'plan',
    Nickname: '魔理沙 ★ Marisa',
    CurrentRating: 15892,
    TargetRating: 16000,
    ProjectedRating: 16004,
    Items: [
        {
            Step: 1,
            Bucket: 'old',
            Action: 'upgrade',
            SongId: 11799,
            Title: 'PANDORA PARADOXXX',
            Type: 'SD',
            IsNew: false,
            LevelIndex: 3,
            Level: '14+',
            Constant: 14.5,
            CurrentAchievement: 99.8412,
            BaselineRating: 312,
            TargetAchievement: 100.5000,
            TargetRating: 326,
            Gain: 14,
            Difficulty: {Kind: 'fitted_ds', Value: 14.34, Personalized: true, Rank: 6, Of: 42},
            Replaced: null,
        },
        {
            Step: 2,
            Bucket: 'old',
            Action: 'entry',
            SongId: 11663,
            Title: 'Solips',
            Type: 'DX',
            IsNew: false,
            LevelIndex: 4,
            Level: '14+',
            Constant: 14.7,
            CurrentAchievement: null,
            BaselineRating: 310,
            TargetAchievement: 100.5000,
            TargetRating: 330,
            Gain: 20,
            Difficulty: {Kind: 'fitted_ds', Value: 14.58, Personalized: false, Rank: 3, Of: 19},
            Replaced: {SongId: 799, Title: 'Oshama Scramble!', LevelIndex: 3, Achievement: 100.5120, Rating: 310},
        },
        {
            Step: 3,
            Bucket: 'old',
            Action: 'upgrade',
            SongId: 834,
            Title: 'U&iVERSE -銀河商店街-',
            Type: 'SD',
            IsNew: false,
            LevelIndex: 3,
            Level: '14',
            Constant: 14.1,
            CurrentAchievement: 100.1850,
            BaselineRating: 304,
            TargetAchievement: 100.5000,
            TargetRating: 317,
            Gain: 13,
            Difficulty: {Kind: 'band_pct', Value: 28.4, Personalized: true, Rank: 11, Of: 54},
            Replaced: null,
        },
        {
            Step: 4,
            Bucket: 'old',
            Action: 'entry',
            SongId: 11526,
            Title: 'Transcend Lights',
            Type: 'DX',
            IsNew: false,
            LevelIndex: 2,
            Level: '13+',
            Constant: 13.9,
            CurrentAchievement: 99.4200,
            BaselineRating: 309,
            TargetAchievement: 100.5000,
            TargetRating: 313,
            Gain: 4,
            Difficulty: {Kind: 'fitted_ds', Value: 13.71, Personalized: false, Rank: 8, Of: 61},
            Replaced: {SongId: 363, Title: 'Garakuta Doll Play', LevelIndex: 3, Achievement: 100.4100, Rating: 309},
        },
        {
            Step: 5,
            Bucket: 'old',
            Action: 'upgrade',
            SongId: 11619,
            Title: 'Sage',
            Type: 'DX',
            IsNew: false,
            LevelIndex: 3,
            Level: '14',
            Constant: 14.3,
            CurrentAchievement: 100.0124,
            BaselineRating: 309,
            TargetAchievement: 100.5000,
            TargetRating: 321,
            Gain: 12,
            Difficulty: null,
            Replaced: null,
        },
        {
            Step: 6,
            Bucket: 'old',
            Action: 'entry',
            SongId: 11538,
            Title: 'QZKago Requiem',
            Type: 'SD',
            IsNew: false,
            LevelIndex: 3,
            Level: '14+',
            Constant: 14.6,
            CurrentAchievement: null,
            BaselineRating: 311,
            TargetAchievement: 100.5000,
            TargetRating: 328,
            Gain: 17,
            Difficulty: {Kind: 'band_pct', Value: 34.2, Personalized: false, Rank: null, Of: null},
            Replaced: {SongId: 456, Title: 'Caliburne ~Story of the Legendary sword~', LevelIndex: 3, Achievement: 100.3800, Rating: 311},
        },
        {
            Step: 7,
            Bucket: 'new',
            Action: 'entry',
            SongId: 11805,
            Title: '系ぎて',
            Type: 'DX',
            IsNew: true,
            LevelIndex: 3,
            Level: '14+',
            Constant: 14.6,
            CurrentAchievement: null,
            BaselineRating: 314,
            TargetAchievement: 100.5000,
            TargetRating: 328,
            Gain: 14,
            Difficulty: {Kind: 'fitted_ds', Value: 14.42, Personalized: true, Rank: 2, Of: 14},
            Replaced: {SongId: 11451, Title: 'raputa', LevelIndex: 3, Achievement: 100.2200, Rating: 314},
        },
        {
            Step: 8,
            Bucket: 'new',
            Action: 'upgrade',
            SongId: 11746,
            Title: 'Λzure Vixen',
            Type: 'DX',
            IsNew: true,
            LevelIndex: 3,
            Level: '14',
            Constant: 14.4,
            CurrentAchievement: 100.2850,
            BaselineRating: 317,
            TargetAchievement: 100.5000,
            TargetRating: 324,
            Gain: 7,
            Difficulty: {Kind: 'fitted_ds', Value: 14.18, Personalized: true, Rank: 4, Of: 26},
            Replaced: null,
        },
        {
            Step: 9,
            Bucket: 'new',
            Action: 'entry',
            SongId: 11221,
            Title: '系ぎて ～Another Episode～ Long Title Overflow Verification',
            Type: 'DX',
            IsNew: true,
            LevelIndex: 4,
            Level: '14',
            Constant: 14.2,
            CurrentAchievement: 99.6500,
            BaselineRating: 313,
            TargetAchievement: 100.5000,
            TargetRating: 319,
            Gain: 6,
            Difficulty: {Kind: 'fitted_ds', Value: 14.05, Personalized: false, Rank: 5, Of: 22},
            Replaced: {SongId: 773, Title: 'World Vanquisher', LevelIndex: 3, Achievement: 100.1200, Rating: 313},
        },
        {
            Step: 10,
            Bucket: 'new',
            Action: 'upgrade',
            SongId: 11102,
            Title: 'Latent Kingdom',
            Type: 'DX',
            IsNew: true,
            LevelIndex: 3,
            Level: '14',
            Constant: 14.1,
            CurrentAchievement: 100.1400,
            BaselineRating: 312,
            TargetAchievement: 100.5000,
            TargetRating: 317,
            Gain: 5,
            Difficulty: {Kind: 'band_pct', Value: 22.5, Personalized: true, Rank: 3, Of: 18},
            Replaced: null,
        },
    ],
}

const DEMO_QUICK: RecommendationCardData = {
    Mode: 'quick',
    Nickname: '魔理沙 ★ Marisa',
    CurrentRating: 15892,
    TargetRating: null,
    ProjectedRating: null,
    Items: [
        DEMO_PLAN.Items[0],
        DEMO_PLAN.Items[1],
        DEMO_PLAN.Items[2],
        DEMO_PLAN.Items[6],
        DEMO_PLAN.Items[7],
    ],
}

const route = useRoute()
const data = ref<RecommendationCardData | null>(null)
const loaded = ref(false)

async function init() {
    try {
        if ('demo' in route.query) {
            const mode = typeof route.query.demo === 'string' ? route.query.demo.toLowerCase() : ''
            const demoPayload = mode === 'quick' ? DEMO_QUICK : DEMO_PLAN
            data.value = demoPayload
            await nextTick()
            await preload(demoPayload)
            return
        }

        const res = await axios.get(context_get, {params: {id: route.query.id, name: 'recommendation'}})
        const payload = (typeof res.data === 'string' ? JSON.parse(res.data) : res.data) as RecommendationCardData
        data.value = payload
        await nextTick()
        await preload(payload)
    } catch {
        data.value = null
    } finally {
        loaded.value = true
    }
}

init()

const isPlan = computed(() => data.value?.Mode === 'plan')
const oldItems = computed(() => data.value?.Items.filter(x => x.Bucket === 'old') ?? [])
const newItems = computed(() => data.value?.Items.filter(x => x.Bucket === 'new') ?? [])
const sectionCount = (count: number) => `${count} ${isPlan.value ? (count === 1 ? 'STEP' : 'STEPS') : (count === 1 ? 'OPTION' : 'OPTIONS')}`

const bgKey = bgKeyOf(3, false)
const accent = DIFF_COLORS[4]
const cardBg = tallCardBackground(bgKey, accent)

async function preload(payload: RecommendationCardData) {
    const assets = new Set<string>()
    for (const item of payload.Items) {
        assets.add(coverSrcOf(item.SongId))
    }

    await Promise.allSettled([
        document.fonts.load("700 18px 'Torus'"),
        document.fonts.load("900 22px 'SEGA NewRodin'"),
        document.fonts.load("900 38px 'Microsoft YaHei'"),
        ...Array.from(assets, src => new Promise<void>(resolve => {
            const img = new Image()
            img.onload = () => resolve()
            img.onerror = () => resolve()
            img.src = src
        })),
    ])
}
</script>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>

<style scoped lang="postcss">
.page-title { font-family: 'Microsoft YaHei',sans-serif; font-weight: 900; font-size: 38px; color: #fff; text-shadow: 0 3px 6px rgba(0,0,0,0.48); white-space: nowrap; }
.page-title-en { font-family: 'Torus',sans-serif; font-weight: 800; font-size: 15px; letter-spacing: 0.2em; color: rgba(255,255,255,0.62); white-space: nowrap; }
.player-line { font-family: 'SEGA NewRodin','Microsoft YaHei',sans-serif; font-weight: 800; font-size: 21px; color: rgba(255,255,255,0.95); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.player-line span { font-family: 'Torus',sans-serif; font-weight: 800; font-size: 15px; letter-spacing: 0.16em; color: rgba(255,255,255,0.62); margin-right: 10px; }
.rating-block { min-width: 260px; text-align: right; font-family: 'Torus',sans-serif; font-variant-numeric: tabular-nums; }
.rating-label { font-weight: 800; font-size: 14px; letter-spacing: 0.2em; color: rgba(255,255,255,0.62); }
.rating-current, .rating-target { font-weight: 900; font-size: 42px; line-height: 1.08; color: #fff; }
.rating-target { color: #e2bdff; }
.rating-arrow { font-size: 24px; color: rgba(255,255,255,0.52); }
.rating-goal { font-family: 'Microsoft YaHei',sans-serif; font-weight: 700; font-size: 15px; color: rgba(255,255,255,0.76); }
.header-rule { height: 2px; border-radius: 9999px; background: linear-gradient(90deg, #dbaaffbb, rgba(255,255,255,0.16)); }
.quick-note { font-family: 'Microsoft YaHei',sans-serif; font-weight: 700; font-size: 15px; color: rgba(255,255,255,0.76); }
.section-head { display: flex; align-items: center; gap: 12px; }
.section-chip { min-width: 66px; padding: 4px 15px; border-radius: 9999px; text-align: center; font-family: 'Torus',sans-serif; font-weight: 900; font-size: 17px; color: #fff; box-shadow: 0 0 0 2px rgba(255,255,255,0.78); }
.old-chip { background: #f04f9d; }
.new-chip-section { background: #3f9eea; }
.section-name { font-family: 'Torus',sans-serif; font-weight: 800; font-size: 16px; letter-spacing: 0.16em; color: rgba(255,255,255,0.84); }
.section-rule { flex: 1; height: 1px; background: rgba(255,255,255,0.18); }
.section-count { font-family: 'Torus',sans-serif; font-weight: 800; font-size: 15px; letter-spacing: 0.1em; color: rgba(255,255,255,0.68); }
.recommend-list { display: flex; flex-direction: column; gap: 14px; }
.foot-note { font-size: 14px; color: rgba(255,255,255,0.62); }
.footer-text { font-size: 14px; letter-spacing: 0.22em; color: rgba(255,255,255,0.58); }
</style>
