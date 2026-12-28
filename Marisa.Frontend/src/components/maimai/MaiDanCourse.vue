<template>
    <MaiCardShell v-if="course" class="mai-dan" :bg-key="bgKey" :accent="accent">
        <!-- ── top meta bar：日服版本 logo（国服年版一档罩两代，区分不了 0.05 版本档） ── -->
        <header class="flex items-center gap-2 flex-nowrap whitespace-nowrap">
            <img :src="verLogo" @error="verLogo = LOGO_FALLBACK" :alt="verMeta.name" :style="logoStyle"
                 class="h-[50px] shrink-0 drop-shadow-[0_3px_8px_rgba(0,0,0,0.4)]">
            <div class="flex-1"></div>
            <span v-if="isFuture" class="future-chip" :style="{'--accent': accent}">{{ FUTURE_LABEL }}</span>
            <img :src="modeBadge" :alt="modeName" class="h-[52px] drop-shadow-[0_3px_8px_rgba(0,0,0,0.4)]">
        </header>

        <!-- ── dan heading（游戏内段位艺术字，已裁 alpha bbox） ── -->
        <div class="dan-heading flex items-center justify-between gap-6 mt-5">
            <img :src="daniTitleSrc" :alt="dani" class="h-[92px] drop-shadow-[0_4px_14px_rgba(0,0,0,0.45)]">
            <div class="ver-name shrink-0">{{ verMeta.name }}</div>
        </div>

        <!-- ── section divider ── -->
        <div class="flex items-center gap-4 mt-5 mb-3">
            <span class="font-rodin text-[20px] tracking-[0.28em] text-white/85 whitespace-nowrap">DAN COURSE</span>
            <div class="flex-1 h-[2px] rounded-full bg-white/25"></div>
        </div>

        <!-- ── 判定规则行 ── -->
        <div class="rules">
            <span class="rule-chip">
                <img :src="lifeIcon" alt="" class="h-[22px]">LIFE <b>{{ course.life }}</b>
            </span>
            <span class="rule-chip"><span class="recover">回复</span> <b>+{{ course.recover }}</b></span>
            <span v-for="d in damages" :key="d.label" class="dmg-box">
                <img :src="d.box" :alt="d.label" class="h-[36px]">
                <b class="dmg-num">−{{ d.value }}</b>
            </span>
        </div>

        <!-- ── 4 tracks ── -->
        <div class="flex flex-col gap-[10px]">
            <div v-for="(s, i) in course.songs" :key="i" class="track-row">
                <span class="track-no">0{{ i + 1 }}</span>
                <MaiCover :song-id="s.id" :size="72" :frame-radius="13" :img-radius="9"/>
                <div class="min-w-0">
                    <div ref="trackTitles" class="t-title">{{ s.title }}</div>
                    <div class="t-artist">{{ s.artist }}</div>
                </div>
                <div class="min-w-0 text-right">
                    <div class="diff-chip" :style="{'--diff': diffColor(s)}">
                        <span class="diff-name">{{ DIFF_NAMES[s.diffIdx] }}</span>
                        <span>{{ s.level ?? '—' }}</span>
                        <template v-if="s.constant != null">
                            <span class="separator">·</span>
                            <span>{{ s.constant.toFixed(1) }}</span>
                        </template>
                    </div>
                    <div v-if="s.charter !== '-'" class="t-charter">{{ s.charter }}</div>
                </div>
            </div>
        </div>

        <footer class="mt-6 flex items-baseline justify-between gap-4">
            <span class="foot-note">谱面定数与谱师为现行数据（水鱼查分器口径）</span>
            <span class="footer-text shrink-0">MARISA BOT · DAN COURSE</span>
        </footer>
    </MaiCardShell>

    <div v-else-if="loaded" class="mai-dan mai-card w-[840px] px-12 py-10 antialiased">
        <div class="missing text-[26px] font-bold">未找到该段位数据</div>
    </div>
</template>

<script setup lang="ts">
import {computed, nextTick, ref, watch, watchEffect} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import MaiCardShell from '@/components/maimai/MaiCardShell.vue'
import MaiCover from '@/components/maimai/MaiCover.vue'
import {DIFF_NAMES, DIFF_COLORS, themeMainOf, bgKeyOf} from '@/components/maimai/utils/song_card'

interface DanSong {
    id: number; title: string; diffIdx: number; level: string | null
    constant: number | null; charter: string; artist: string
}
interface DanCourse {
    version: string; mode: number; dani: string; daniId: number
    life: number; recover: number; damage: number[]; songs: DanSong[]
}

// 版本档 → 显示名 + 日服 logo 素材号 + 素材左侧透明留白（alpha bbox 实测，用于视觉左对齐）
const VER_META: Record<string, { name: string; code: number; trim: number }> = {
    '1.17': {name: 'Splash PLUS',   code: 215, trim: 8},
    '1.20': {name: 'UNiVERSE',      code: 220, trim: 24},
    '1.25': {name: 'UNiVERSE PLUS', code: 225, trim: 23},
    '1.30': {name: 'FESTiVAL',      code: 230, trim: 19},
    '1.35': {name: 'FESTiVAL PLUS', code: 235, trim: 19},
    '1.40': {name: 'BUDDiES',       code: 240, trim: 42},
    '1.45': {name: 'BUDDiES PLUS',  code: 245, trim: 45},
    '1.50': {name: 'PRiSM',         code: 250, trim: 29},
    '1.55': {name: 'PRiSM PLUS',    code: 255, trim: 1},
    '1.60': {name: 'CiRCLE',        code: 260, trim: 17},
    '1.65': {name: 'CiRCLE PLUS',   code: 265, trim: 20},
    '1.70': {name: 'MAGiCAL',       code: 270, trim: 40},
}
const LOGO_FALLBACK = '/assets/maimai/version/maimaidx.png'
const FUTURE_VERSIONS = ['1.65', '1.70']
const FUTURE_LABEL = '未来版本'

const route = useRoute()
const isDemo = route.query.demo !== undefined
const demoMode = typeof route.query.demo === 'string' ? route.query.demo.trim() : ''
const ver  = String(route.query.ver ?? (isDemo && demoMode === 'future' ? '1.65' : '1.60'))
const dani = String(route.query.dani ?? (isDemo ? (demoMode && demoMode !== '1' && demoMode !== 'true' && demoMode !== 'future' ? demoMode : '真十段') : ''))

const course = ref<DanCourse | null>(null)
const loaded = ref(false)
axios.get('/assets/maimai/dan_courses.json').then(r => {
    course.value = (r.data as DanCourse[]).find(c => c.version === ver && c.dani === dani) ?? null
    loaded.value = true
})

const trackTitles = ref<HTMLElement[]>([])
watch(course, async () => {
    await nextTick()
    await document.fonts.ready
    for (const el of trackTitles.value) el.classList.remove('compact')
    for (const el of trackTitles.value) {
        // NewRodin 下缘会多出几像素，按半行容差判断是否真的出现了第三行。
        const lineHeight = parseFloat(getComputedStyle(el).lineHeight)
        if (el.scrollHeight > 2.5 * lineHeight) el.classList.add('compact')
    }
})

const verMeta  = computed(() => VER_META[ver] ?? {name: ver, code: 0, trim: 0})
const verLogo  = ref('')
watchEffect(() => { verLogo.value = `/assets/maimai/version/jp/Ver${verMeta.value.code}.png` })
const logoStyle = computed(() => ({marginLeft: `${(-verMeta.value.trim * (50 / 160)).toFixed(1)}px`}))
const isFuture = computed(() => FUTURE_VERSIONS.includes(ver))
const modeName = computed(() => course.value?.mode === 2 ? '真段位認定' : '段位認定')

// 游戏内素材：段位艺术字按 daniId 对齐（01-10 普通 / 12-23 真系），圆章/心形按模式取色
const DAN = '/assets/maimai/dan'
const daniTitleSrc = computed(() => `${DAN}/UI_DNM_DaniTitle_${String(course.value?.daniId ?? 1).padStart(2, '0')}.png`)
const modeBadge = computed(() => course.value?.mode === 2
    ? `${DAN}/UI_DNM_Separator_ShinDani_Right.png`
    : `${DAN}/UI_DNM_Separator_Dani_Right.png`)
const lifeIcon = computed(() => course.value?.mode === 2
    ? `${DAN}/UI_DNM_Icon_Life_04.png`
    : `${DAN}/UI_DNM_Icon_Life_01.png`)

// PERFECT 全 course 均不扣血，官方胶囊只有 GREAT/GOOD/MISS 三件（数值叠加在胶囊右段）
const DAMAGE_BOXES = [null, 'UI_DNM_Box_Damage_01.png', 'UI_DNM_Box_Damage_02.png', 'UI_DNM_Box_Damage_03.png']
const DAMAGE_LABELS = ['PERFECT', 'GREAT', 'GOOD', 'MISS']
const damages = computed(() =>
    (course.value?.damage ?? [])
        .map((value, i) => ({label: DAMAGE_LABELS[i], value, box: `${DAN}/${DAMAGE_BOXES[i]}`}))
        .filter((d, i) => d.value > 0 && i > 0))

const topIdx = computed(() => Math.max(...(course.value?.songs.map(s => s.diffIdx) ?? [0])))
const bgKey  = computed(() => bgKeyOf(topIdx.value, false))
const accent = computed(() => themeMainOf(topIdx.value, false))

function diffColor(s: DanSong) { return DIFF_COLORS[s.diffIdx] ?? '#999' }
</script>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>

<style scoped lang="postcss">
.future-chip {
    padding: 0 13px 2px;
    border-radius: 10px;
    background: #1b152b;
    box-shadow: inset 0 0 0 1px color-mix(in srgb, var(--accent) 52%, #fff2);
    font: 700 15px/30px 'Microsoft YaHei', sans-serif;
    color: #f6f1ff;
}

.dan-heading img {
    background: radial-gradient(ellipse 50% 48% at 50% 52%, #0804124d, transparent);
}

.ver-name {
    font: 700 24px 'SEGA NewRodin', sans-serif;
    color: #ffffffd9;
    white-space: nowrap;
}

.rules {
    display: grid;
    grid-template-columns: 136px 108px;
    grid-auto-flow: column;
    grid-auto-columns: 156px;
    justify-content: space-between;
    gap: 8px;
    margin-bottom: 16px;
    font: 700 15px/1 'SEGA NewRodin', sans-serif;
    white-space: nowrap;
}

.rule-chip {
    display: flex;
    align-items: center;
    justify-content: space-between;
    height: 36px;
    padding: 0 5px 0 10px;
    border-radius: 18px;
    background: linear-gradient(#ffffff30, #ffffff16), #17132885;
    box-shadow: inset 0 1px 0 #ffffff40, inset 0 0 0 1px #ffffff26;
    color: #f1ecfb;
}

.rule-chip b {
    min-width: 52px;
    border-radius: 13px;
    background: #0b0818d9;
    box-shadow: 0 1px 0 #ffffff24;
    text-align: center;
    line-height: 26px;
    color: #fff;
}

.recover {
    flex: 1;
    padding: 0 5px 2px 0;
    text-align: center;
    font: 700 16px 'Microsoft YaHei', sans-serif;
}

/* 104×24 素材放大 1.5 倍，心形到 x≈99，黑槽右缘 x≈148，留 42px 放下 −10。 */
.dmg-box { position: relative; }
.dmg-num {
    position: absolute;
    inset: 0 13px 0 101px;
    line-height: 34px;
    text-align: right;
}

.track-row {
    display: grid;
    grid-template-columns: 24px 82px minmax(0, 1fr) 252px;
    align-items: center;
    column-gap: 16px;
    padding: 10px 16px 10px 12px;
    border-radius: 16px;
    background: linear-gradient(110deg, #ffffff18, #ffffff0c);
    box-shadow: inset 0 1px 0 #ffffff24, inset 0 0 0 1px #ffffff12;
    font-family: 'SEGA NewRodin', 'Microsoft YaHei', sans-serif;
    font-weight: 700;
}

.track-no {
    font-size: 15px;
    letter-spacing: -.05em;
    text-align: center;
    color: #ffffffa6;
}

.t-title {
    display: -webkit-box;
    -webkit-box-orient: vertical;
    -webkit-line-clamp: 2;
    overflow: hidden;
    overflow-wrap: anywhere;
    text-wrap: balance;
    font-size: 22px;
    line-height: 1.3;
    text-shadow: 0 2px 3px #0005;
}

.t-title.compact { font-size: 20px; letter-spacing: -.02em; }

.t-artist, .t-charter {
    margin-top: 4px;
    font-size: 14px;
    line-height: 20px;
    color: #ffffffc9;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
}

.t-charter { margin-top: 1px; margin-bottom: 3px; }

.diff-chip {
    display: grid;
    grid-template-columns: 1fr 40px 16px 46px;
    align-items: center;
    padding: 0 12px;
    border-radius: 10px;
    background: color-mix(in srgb, var(--diff) 10%, #100c1d80);
    box-shadow: inset 0 0 0 1px color-mix(in srgb, var(--diff) 28%, transparent);
    font-size: 16px;
    line-height: 34px;
    color: #faf7ff;
    white-space: nowrap;
}

.diff-name {
    text-align: left;
    color: color-mix(in srgb, var(--diff) 72%, white);
}

.separator { text-align: center; color: #ffffff80; }

.missing { font-family: 'Microsoft YaHei', sans-serif; }
.foot-note { font-size: 14px; color: #ffffffbf; }
.footer-text { font-size: 12px; color: #ffffff80; letter-spacing: .24em; }

</style>
