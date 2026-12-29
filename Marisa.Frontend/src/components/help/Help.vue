<template>
    <MaiCardShell class="help-card" :bg-key="bgKey" accent="#5ed4ff" :width="960" pad-bottom="pb-8">
        <header class="help-header">
            <div>
                <div class="eyebrow">{{ customMeta.eyebrow || 'MARISA BOT · COMMAND DIRECTORY' }}</div>
                <div class="title-row">
                    <h1 v-if="contextIdQuery && customMeta.title">{{ customMeta.title }}</h1>
                    <h1 v-else-if="pluginQuery">插件帮助 · <span class="plugin-name">{{ pluginDisplayName }}</span></h1>
                    <h1 v-else>MarisaBot 使用指南</h1>
                    <span class="version-chip">{{ customMeta.chip || (isDetailMode ? 'PLUGIN DETAIL' : 'QUICK START') }}</span>
                </div>
                <p class="subtitle">
                    <template v-if="contextIdQuery && customMeta.subtitle">
                        <span v-html="renderSafeDoc(customMeta.subtitle)"></span>
                    </template>
                    <template v-else-if="pluginQuery">
                        命令格式：<code>主命令 子命令 [参数]</code> · 支持直接发送 <code>help</code> 返回总览卡片
                    </template>
                    <template v-else>
                        高频指令一屏速查 · 发送 <code>help mai</code> / <code>help chu</code> / <code>help ai</code> / <code>help osu</code> 查看完整子命令
                    </template>
                </p>
            </div>
        </header>

        <!-- Mode 1: Plugin Detail View (/help?plugin=...) or Custom Help Document (/help?id=...) -->
        <section v-if="isDetailMode" class="detail-body">
            <div v-if="loading" class="state-box">正在加载帮助文档…</div>
            <div v-else-if="error" class="state-box state-error">{{ error }}</div>
            <div v-else-if="helpData.length === 0" class="state-box">
                <template v-if="pluginQuery">
                    未找到名为「{{ pluginQuery }}」的插件，试试发送 <code>help mai</code>、<code>help chu</code>、<code>help ai</code> 或 <code>help osu</code>。
                </template>
                <template v-else>
                    未找到对应的帮助文档内容，请稍后重试。
                </template>
            </div>
            <div v-else class="detail-list">
                <HelpSection v-for="(section, i) in helpData" :key="i" :section="section" :depth="0" />
            </div>
        </section>

        <!-- Mode 2: Modern Single-Screen Quick-Start Card (/help) -->
        <section v-else class="overview-grid">
            <article v-for="group in quickGroups" :key="group.id" class="module-card" :style="{ '--card-accent': group.accent }">
                <div class="module-head">
                    <span class="module-icon" aria-hidden="true">
                        <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor"
                             stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
                            <path :d="group.icon" />
                        </svg>
                    </span>
                    <h2>{{ group.title }}</h2>
                    <span class="module-tag">{{ group.tag }}</span>
                </div>
                <div class="cmd-list">
                    <div v-for="item in group.items" :key="item.cmd" class="cmd-row">
                        <code class="cmd-code">{{ item.cmd }}</code>
                        <span class="cmd-desc">{{ item.desc }}<span v-if="item.tail" class="keep">{{ item.tail }}</span></span>
                    </div>
                </div>
            </article>
        </section>

        <footer class="help-footer">
            <span v-if="contextIdQuery && customMeta.footer" v-html="renderSafeDoc(customMeta.footer)"></span>
            <span v-else>提示：舞萌 / 中二指令均支持在末尾 <code>@群友</code> 查询他人成绩 · 群聊可引用战绩卡片 <code>@魔理沙</code> 锐评</span>
            <strong>MARISA BOT · HELP</strong>
        </footer>
    </MaiCardShell>
</template>

<script setup lang="ts">
import {computed, onMounted, ref} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {context_get, host} from '@/GlobalVars'
import {bgKeyOf} from '@/components/maimai/utils/song_card'
import MaiCardShell from '@/components/maimai/MaiCardShell.vue'
import HelpSection from '@/components/help/HelpSection.vue'
import {renderDoc} from '@/components/help/render'

interface HelpNode {
    cmd: string[]
    doc: string
    param?: string
    sub: HelpNode[]
}

interface CustomHelpMeta {
    eyebrow?: string
    title?: string
    chip?: string
    subtitle?: string
    footer?: string
}

interface CustomHelpPayload extends CustomHelpMeta {
    sections?: HelpNode[]
}

interface QuickCommandItem {
    cmd: string
    desc: string
    tail?: string
}

interface QuickCommandGroup {
    id: string
    tag: string
    title: string
    accent: string
    icon: string
    items: QuickCommandItem[]
}

const route = useRoute()
const bgKey = bgKeyOf(3, false)
const pluginQuery = computed(() => {
    const q = route.query.plugin
    return typeof q === 'string' && q.trim() ? q.trim() : ''
})
const contextIdQuery = computed(() => {
    const q = route.query.id
    return typeof q === 'string' && q.trim() ? q.trim() : ''
})
const isDetailMode = computed(() => Boolean(pluginQuery.value || contextIdQuery.value))

function renderSafeDoc(text: string): string {
    const escaped = text
        .replace(/&/g, '&amp;')
        .replace(/</g, '&lt;')
        .replace(/>/g, '&gt;')
    return renderDoc(escaped)
}

const pluginDisplayName = computed(() => {
    const key = pluginQuery.value.toLowerCase()
    const map: Record<string, string> = {
        maimaidx: '舞萌 DX (MaiMaiDx)',
        mai: '舞萌 DX (MaiMaiDx)',
        chunithm: '中二节奏 (Chunithm)',
        chu: '中二节奏 (Chunithm)',
        marisachat: 'AI 魔理沙 (MarisaChat)',
        ai: 'AI 魔理沙 (MarisaChat)',
        osu: 'osu! (Osu)',
        game: '群聊猜歌 (Game)',
    }
    return map[key] ?? pluginQuery.value
})

const quickGroups: QuickCommandGroup[] = [
    {
        id: 'maimai',
        tag: 'MAIMAI DX',
        title: '舞萌 DX · 查分与谱面分析',
        accent: '#f5c451',
        icon: 'M12 2a10 10 0 1 0 10 10M18 3l3 3M12 15V7l4 2M12 15a2.5 2 0 1 1-5 0 2.5 2 0 1 1 5 0Z',
        items: [
            {cmd: 'mai b50', desc: 'B35 + B15（DX 2027 双版本与 ', tail: 'AP+1）'},
            {cmd: 'mai 查歌 <曲名/ID>', desc: '单曲定数、物量、版本与谱师'},
            {cmd: 'mai 分数 <曲名>', desc: '全难度成绩与 DX 分数进度'},
            {cmd: 'mai 含金量 / 水分', desc: 'B50 拟合定数偏差与含金量'},
            {cmd: 'mai 容错 <难度><曲名>', desc: '绝赞/Tap/Hold/Slide 掉分容错'},
            {cmd: 'mai 吃分 / 课题 / vs', desc: '推分、三档课题与多人对战'},
        ],
    },
    {
        id: 'chunithm',
        tag: 'CHUNITHM',
        title: '中二节奏 · 查分与 OP 进度',
        accent: '#5ed4ff',
        icon: 'M6 3 3 21M12 3v18M18 3l3 18M2 17h20M4 10h4m2-4h4m2 6h4',
        items: [
            {cmd: 'chu b50', desc: 'B30 + R10 / B50 成绩卡'},
            {cmd: 'chu op [版本/定数/分类]', desc: 'OverPower 总进度与缺口'},
            {cmd: 'chu 查歌 / 分数 <曲名>', desc: '查定数、物量与', tail: '个人成绩'},
            {cmd: 'chu 完成表 <定数/版本>', desc: '生成指定范围的成绩完成表'},
            {cmd: 'chu vs @群友 <曲名>', desc: '双人或多人曲目对战'},
        ],
    },
    {
        id: 'ai',
        tag: 'AI AGENT',
        title: 'AI 魔理沙对话 · 锐评与画图',
        accent: '#c084fc',
        icon: 'M14 2c1 6 2 7 8 8-6 1-7 2-8 8-1-6-2-7-8-8 6-1 7-2 8-8ZM3 21l6-6M4 3v4M2 5h4m13 12v4m-2-2h4',
        items: [
            {cmd: '@魔理沙 <问题/聊天>', desc: '联网查证、音游攻略与闲聊'},
            {cmd: '引用卡片 @魔理沙', desc: '锐评 B50 等成绩图'},
            {cmd: '@魔理沙 画 <画面描述>', desc: 'AI 绘图与参考图风格创作'},
            {cmd: '@魔理沙 <曲名>手序怎么打', desc: '按原谱生成分色', tail: '参考手序图'},
        ],
    },
    {
        id: 'bind',
        tag: 'ACCOUNT & SYNC',
        title: '账号绑定 & 机厅扫码导分',
        accent: '#4ade80',
        icon: 'M10 7l2-2a5 5 0 0 1 7 7l-2 2M14 17l-2 2a5 5 0 0 1-7-7l2-2M9 15l6-6M3 7V3h4m14 14v4h-4',
        items: [
            {cmd: 'mai bind 水鱼 / 落雪', desc: '用 OAuth 绑定水鱼或落雪'},
            {cmd: 'chu bind 水鱼 / 落雪', desc: '绑定中二节奏查分器'},
            {cmd: 'mai 导', desc: '发送机厅微信二维码，同步至双查分器'},
            {cmd: 'mai 数据源 水鱼/落雪', desc: '切换默认查分数据源'},
        ],
    },
    {
        id: 'summary',
        tag: 'VERSION & TOOLS',
        title: '版本总结 · 段位 · 牌子与拟合',
        accent: '#fb7185',
        icon: 'M3 7V5a2 2 0 0 1 2-2h13M12 18H5a2 2 0 0 1-2-2V9h18v2M4 13h5M21 16a3 3 0 1 1-6 0 3 3 0 0 1 6 0ZM16 19v3l2-1 2 1v-3',
        items: [
            {cmd: 'mai 版本总结 / 编辑', desc: '生成或编辑 DX 2026 总结海报'},
            {cmd: 'mai 牌子 <牌子名>', desc: '将/极/神/舞舞进度（含丸/廻）'},
            {cmd: 'mai 段位 <段位名>', desc: '真段位与段位认定四首课题曲'},
            {cmd: 'mai 拟合 <曲名>', desc: '实测拟合难度曲线与 AP 率'},
        ],
    },
    {
        id: 'fun',
        tag: 'GROUP FUN',
        title: '群聊趣味 & 常用工具',
        accent: '#60a5fa',
        icon: 'M8 6h8q4 0 5 6l1 5c.5 3-2.5 4-4.5 2L15 16H9l-2.5 3c-2 2-5 1-4.5-2l1-5q1-6 5-6ZM6 11h4m-2-2v4m7-1h.1m2-2h.1',
        items: [
            {cmd: ':game guess', desc: '舞萌 / 中二群聊猜歌'},
            {cmd: ':game friberg', desc: '多线索推理猜谱（Wordle 玩法）'},
            {cmd: '吃什么 / 今日人品', desc: '群内随机菜单与今日运势'},
            {cmd: '翻译 <文本> / 选 <A/B>', desc: '多语翻译与随机二选一'},
        ],
    },
]

const helpData = ref<HelpNode[]>([])
const customMeta = ref<CustomHelpMeta>({})
const loading = ref(false)
const error = ref('')

onMounted(async () => {
    if (!isDetailMode.value) return
    loading.value = true
    try {
        if (contextIdQuery.value) {
            const resp = await axios.get<CustomHelpPayload | HelpNode[]>(context_get, {
                params: {id: contextIdQuery.value, name: 'help'},
            })
            if (Array.isArray(resp.data)) {
                helpData.value = resp.data
            } else if (resp.data && typeof resp.data === 'object') {
                helpData.value = Array.isArray(resp.data.sections) ? resp.data.sections : []
                customMeta.value = {
                    eyebrow: resp.data.eyebrow,
                    title: resp.data.title,
                    chip: resp.data.chip,
                    subtitle: resp.data.subtitle,
                    footer: resp.data.footer,
                }
            } else {
                helpData.value = []
            }
        } else if (pluginQuery.value) {
            const resp = await axios.get(`${host}/Help/Get`, {params: {name: pluginQuery.value}})
            helpData.value = Array.isArray(resp.data) ? resp.data : []
        }
    } catch (e) {
        if (axios.isAxiosError(e) && e.response) {
            error.value = `${e.response.status}: ${e.response.data?.message ?? e.message}`
        } else {
            error.value = '加载帮助数据失败，请稍后重试'
        }
    } finally {
        loading.value = false
    }
})
</script>

<style scoped lang="postcss" src="@/assets/css/maimai/song_card.pcss"/>

<style scoped lang="postcss">
.help-card {
    color: #f4f7ff;
    font-family: 'Microsoft YaHei', 'PingFang SC', sans-serif;
    word-break: normal;
    overflow-wrap: break-word;
}

.eyebrow {
    font-family: 'Torus', sans-serif;
    font-size: 14px;
    font-weight: 800;
    letter-spacing: 0.18em;
    color: #b8b4d7;
}

.title-row {
    margin-top: 8px;
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 14px;
}

h1 {
    min-width: 0;
    font-family: 'Torus', 'Resource Han Rounded', 'Microsoft YaHei', 'PingFang SC', sans-serif;
    font-size: 36px;
    line-height: 1.15;
    font-weight: 900;
    letter-spacing: 0.02em;
    text-shadow: 0 2px 5px rgba(0, 0, 0, 0.28);
    text-wrap: balance;
}

.plugin-name {
    display: inline-block;
    max-width: 100%;
}

.version-chip {
    padding: 5px 14px;
    border-radius: 9999px;
    border: 1px solid rgba(94, 212, 255, 0.42);
    background: rgba(94, 212, 255, 0.1);
    color: #9be8ff;
    font-family: 'Torus', sans-serif;
    font-size: 13px;
    font-weight: 800;
    letter-spacing: 0.1em;
    white-space: nowrap;
}

.subtitle {
    margin-top: 10px;
    font-size: 15px;
    color: #ccd0e7;
    line-height: 1.5;
}

.subtitle code,
.help-footer code,
.state-box code,
.subtitle :deep(.text-cyan-400),
.help-footer :deep(.text-cyan-400) {
    padding: 2px 7px;
    border-radius: 6px;
    background: rgba(255, 255, 255, 0.1);
    color: #8ee8ff;
    font-family: Consolas, ui-monospace, 'Microsoft YaHei', 'PingFang SC', monospace;
    font-size: 14px;
    font-weight: 700;
}

.subtitle :deep(.font-bold.text-white),
.help-footer :deep(.font-bold.text-white) {
    color: #ffffff;
    font-weight: 700;
}

.overview-grid {
    margin-top: 24px;
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 16px;
}

.module-card {
    position: relative;
    min-width: 0;
    padding: 18px;
    border-radius: 18px;
    background: radial-gradient(ellipse 270px 88px at 0 0,
        color-mix(in srgb, var(--card-accent) 8%, transparent), transparent), rgba(10, 13, 30, .72);
    border: 1px solid rgb(255 255 255 / 12%);
    box-shadow: inset 0 1px rgb(255 255 255 / 7%), 0 8px 20px rgb(0 0 0 / 16%);
}

.module-card::before {
    content: '';
    position: absolute;
    left: 0;
    top: 16px;
    bottom: 16px;
    width: 3px;
    border-radius: 9999px;
    background: var(--card-accent, #5ed4ff);
}

.module-head {
    display: grid;
    grid-template-columns: 30px minmax(0, 1fr) auto;
    align-items: center;
    gap: 9px;
    margin-bottom: 12px;
    padding-bottom: 10px;
    border-bottom: 1px solid rgba(255, 255, 255, 0.08);
}

.module-icon {
    display: grid;
    place-items: center;
    width: 30px;
    height: 30px;
    color: var(--card-accent);
    background: color-mix(in srgb, currentColor 10%, transparent);
    border: 1px solid color-mix(in srgb, currentColor 18%, transparent);
    border-radius: 9px;
}

.module-tag {
    font-family: 'Torus', sans-serif;
    font-size: 11px;
    font-weight: 700;
    letter-spacing: 0.09em;
    color: var(--card-accent);
}

.module-head h2 {
    font-size: 17px;
    font-weight: 700;
    line-height: 1.4;
    text-wrap: balance;
    color: #ffffff;
}

.cmd-list {
    display: flex;
    flex-direction: column;
    gap: 9px;
}

.cmd-row {
    display: flex;
    align-items: baseline;
    gap: 10px;
    line-height: 1.45;
}

.cmd-code {
    flex: 0 0 auto;
    padding: 2px 7px;
    border-radius: 7px;
    background: rgb(245 196 81 / 8%);
    border: 1px solid rgb(245 196 81 / 16%);
    color: #ffd57e;
    font-family: Consolas, ui-monospace, 'Microsoft YaHei', 'PingFang SC', monospace;
    font-size: 14px;
    font-weight: 700;
    white-space: nowrap;
}

.cmd-desc {
    flex: 1 1 0;
    min-width: 0;
    font-size: 14px;
    line-height: 1.5;
    text-wrap: balance;
    color: #dde2f4;
}

.keep {
    white-space: nowrap;
}

.detail-body {
    margin-top: 22px;
}

.detail-list {
    display: flex;
    flex-direction: column;
    gap: 8px;
}

.state-box {
    padding: 22px 24px;
    border-radius: 16px;
    background: rgba(7, 10, 24, 0.55);
    border: 1px solid rgba(255, 255, 255, 0.12);
    font-size: 16px;
    color: rgba(235, 240, 255, 0.85);
}

.state-error {
    color: #fca5a5;
    border-color: rgba(248, 113, 113, 0.4);
}

.help-footer {
    margin-top: 22px;
    padding-top: 14px;
    border-top: 1px solid rgba(255, 255, 255, 0.1);
    display: flex;
    align-items: baseline;
    justify-content: space-between;
    gap: 16px;
    font-size: 13px;
    color: #bdc1db;
}

.help-footer strong {
    font-family: 'Torus', sans-serif;
    letter-spacing: 0.18em;
    color: #999ab6;
    white-space: nowrap;
}

@media (min-width: 769px) and (max-width: 959px) {
    .help-card {
        width: 100% !important;
    }

    .help-card :deep(> .relative) {
        padding-inline: 16px;
    }

    .module-head {
        grid-template-columns: 30px minmax(0, 1fr);
        gap: 1px 8px;
    }

    .module-icon {
        grid-row: span 2;
    }
}

/* 保留 200px 下限，避免 Puppeteer 的 1×1 初始视口进入移动布局。 */
@media (min-width: 200px) and (max-width: 768px) {
    .help-card {
        width: 100% !important;
        max-width: 100%;
        min-height: 100vh;
        min-height: 100dvh;
        box-sizing: border-box;
    }

    .help-card :deep(> .relative) {
        padding: 24px 16px 28px !important;
    }

    .eyebrow {
        font-size: 12px;
    }

    .title-row {
        gap: 8px 10px;
    }

    h1 {
        font-size: 26px;
    }

    .version-chip {
        font-size: 11px;
        padding: 3px 10px;
    }

    .subtitle {
        font-size: 13px;
        line-height: 1.6;
    }

    .subtitle code,
    .help-footer code,
    .state-box code {
        font-size: 12px;
        padding: 1px 6px;
    }

    .overview-grid {
        margin-top: 18px;
        grid-template-columns: minmax(0, 1fr);
        gap: 12px;
    }

    .module-card {
        padding: 14px 14px 14px 16px;
        border-radius: 14px;
    }

    .module-head {
        grid-template-columns: 30px minmax(0, 1fr);
        gap: 1px 8px;
        margin-bottom: 10px;
        padding-bottom: 8px;
    }

    .module-icon {
        grid-row: span 2;
    }

    .module-head h2 {
        font-size: 16px;
    }

    .cmd-list {
        gap: 10px;
    }

    .cmd-row {
        flex-direction: column;
        align-items: flex-start;
        gap: 4px;
    }

    .cmd-code {
        max-width: 100%;
        font-size: 13px;
        white-space: normal;
        text-wrap: balance;
    }

    .cmd-desc {
        flex: auto;
        max-width: 100%;
    }

    .keep, .help-footer strong {
        white-space: normal;
    }

    .help-footer {
        flex-direction: column;
        align-items: flex-start;
        gap: 8px;
        font-size: 12px;
        line-height: 1.6;
    }
}
</style>
