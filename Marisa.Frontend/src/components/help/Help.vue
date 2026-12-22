<template>
    <MaiCardShell class="help-card" :bg-key="bgKey" accent="#5ed4ff" :width="960" pad-bottom="pb-8">
        <header class="help-header">
            <div>
                <div class="eyebrow">MARISA BOT · COMMAND DIRECTORY</div>
                <div class="title-row">
                    <h1>{{ pluginQuery ? `插件帮助 · ${pluginDisplayName}` : 'MarisaBot 使用指南' }}</h1>
                    <span class="version-chip">{{ pluginQuery ? 'PLUGIN DETAIL' : 'QUICK START' }}</span>
                </div>
                <p class="subtitle">
                    <template v-if="pluginQuery">
                        命令格式：<code>主命令 子命令 [参数]</code> · 支持直接发送 <code>help</code> 返回总览卡片
                    </template>
                    <template v-else>
                        高频指令一屏速查 · 发送 <code>help mai</code> / <code>help chu</code> / <code>help ai</code> / <code>help osu</code> 查看完整子命令
                    </template>
                </p>
            </div>
        </header>

        <!-- Mode 1: Plugin Detail View (/help?plugin=...) -->
        <section v-if="pluginQuery" class="detail-body">
            <div v-if="loading" class="state-box">正在加载插件帮助文档…</div>
            <div v-else-if="error" class="state-box state-error">{{ error }}</div>
            <div v-else-if="helpData.length === 0" class="state-box">
                未找到名为「{{ pluginQuery }}」的插件，试试发送 <code>help mai</code>、<code>help chu</code>、<code>help ai</code> 或 <code>help osu</code>。
            </div>
            <div v-else class="detail-list">
                <HelpSection v-for="(section, i) in helpData" :key="i" :section="section" :depth="0" />
            </div>
        </section>

        <!-- Mode 2: Modern Single-Screen Quick-Start Card (/help) -->
        <section v-else class="overview-grid">
            <article v-for="group in quickGroups" :key="group.id" class="module-card" :style="{ '--card-accent': group.accent }">
                <div class="module-head">
                    <span class="module-tag">{{ group.tag }}</span>
                    <h2>{{ group.title }}</h2>
                </div>
                <div class="cmd-list">
                    <div v-for="item in group.items" :key="item.cmd" class="cmd-row">
                        <code class="cmd-code">{{ item.cmd }}</code>
                        <span class="cmd-desc">{{ item.desc }}</span>
                    </div>
                </div>
            </article>
        </section>

        <footer class="help-footer">
            <span>提示：舞萌 / 中二指令均支持在末尾 <code>@群友</code> 查询他人成绩 · 群聊可引用战绩卡片 <code>@魔理沙</code> 锐评</span>
            <strong>MARISA BOT · HELP</strong>
        </footer>
    </MaiCardShell>
</template>

<script setup lang="ts">
import {computed, onMounted, ref} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {host} from '@/GlobalVars'
import {bgKeyOf} from '@/components/maimai/utils/song_card'
import MaiCardShell from '@/components/maimai/MaiCardShell.vue'
import HelpSection from '@/components/help/HelpSection.vue'

interface HelpNode {
    cmd: string[]
    doc: string
    param?: string
    sub: HelpNode[]
}

interface QuickCommandItem {
    cmd: string
    desc: string
}

interface QuickCommandGroup {
    id: string
    tag: string
    title: string
    accent: string
    items: QuickCommandItem[]
}

const route = useRoute()
const bgKey = bgKeyOf(3, false)
const pluginQuery = computed(() => {
    const q = route.query.plugin
    return typeof q === 'string' && q.trim() ? q.trim() : ''
})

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
        items: [
            {cmd: 'mai b50', desc: '查询 B35 + B15（含 DX 2027 双版本与 AP+1）'},
            {cmd: 'mai 查歌 <曲名/ID>', desc: '单曲定数、物量、版本与谱师详情'},
            {cmd: 'mai 分数 <曲名>', desc: '单曲全难度成绩与 DX 分数进度'},
            {cmd: 'mai 含金量 / 水分', desc: 'B50 拟合定数偏差与含金量体检'},
            {cmd: 'mai 容错 <难度><曲名>', desc: '绝赞/Tap/Hold/Slide 掉分容错计算'},
            {cmd: 'mai 吃分 / 课题 / vs', desc: '推分推荐、三档课题、双人/多人对战'},
        ],
    },
    {
        id: 'chunithm',
        tag: 'CHUNITHM',
        title: '中二节奏 · 查分与 OP 进度',
        accent: '#5ed4ff',
        items: [
            {cmd: 'chu b50', desc: '查询中二 B30 + R10 / B50 成绩卡'},
            {cmd: 'chu op [版本/定数/分类]', desc: '查看 OverPower 总进度与缺口'},
            {cmd: 'chu 查歌 / 分数 <曲名>', desc: '查询单曲定数、物量与个人成绩'},
            {cmd: 'chu 完成表 <定数/版本>', desc: '生成指定范围成绩完成表'},
            {cmd: 'chu vs @群友 <曲名>', desc: '发起双人或多人曲目对战'},
        ],
    },
    {
        id: 'ai',
        tag: 'AI AGENT',
        title: 'AI 魔理沙对话 · 锐评与画图',
        accent: '#c084fc',
        items: [
            {cmd: '@魔理沙 <问题/聊天>', desc: '联网查证、音游攻略与魔理沙风格闲聊'},
            {cmd: '引用卡片 @魔理沙', desc: '引用 B50 等成绩图直接精准锐评'},
            {cmd: '@魔理沙 画 <画面描述>', desc: 'AI 生图与参考图风格创作'},
            {cmd: '@魔理沙 <曲名>手序怎么打', desc: '结合原谱生成带手色标号的参考手序图'},
        ],
    },
    {
        id: 'bind',
        tag: 'ACCOUNT & SYNC',
        title: '账号绑定 & 机厅扫码导分',
        accent: '#4ade80',
        items: [
            {cmd: 'mai bind 水鱼 / 落雪', desc: '一键绑定水鱼或落雪 OAuth 查分器'},
            {cmd: 'chu bind 水鱼 / 落雪', desc: '绑定中二节奏查分器数据源'},
            {cmd: 'mai 导', desc: '发送机厅微信二维码，一键同步至双查分器'},
            {cmd: 'mai 数据源 水鱼/落雪', desc: '切换默认优先查分数据源'},
        ],
    },
    {
        id: 'summary',
        tag: 'VERSION & TOOLS',
        title: '版本总结 · 段位 · 牌子与拟合',
        accent: '#fb7185',
        items: [
            {cmd: 'mai 版本总结 / 编辑', desc: '生成或在线自定义 DX 2026 版本总结海报'},
            {cmd: 'mai 牌子 <牌子名>', desc: '查询各代将/极/神/舞舞完成进度（含丸/廻）'},
            {cmd: 'mai 段位 <段位名>', desc: '查看真段位/段位认定四首课题曲'},
            {cmd: 'mai 拟合 <曲名>', desc: '查看玩家实测拟合难度曲线与 AP 率'},
        ],
    },
    {
        id: 'fun',
        tag: 'GROUP FUN',
        title: '群聊趣味 & 常用工具',
        accent: '#38bdf8',
        items: [
            {cmd: ':game guess', desc: '群聊舞萌 / 中二猜歌小游戏'},
            {cmd: ':game friberg', desc: '多维度线索推理猜谱（Wordle 玩法）'},
            {cmd: '吃什么 / 今日人品', desc: '按群隔离的随机菜单与今日运势'},
            {cmd: '翻译 <文本> / 选 <A/B>', desc: '多语种快速翻译与随机决策助手'},
        ],
    },
]

const helpData = ref<HelpNode[]>([])
const loading = ref(false)
const error = ref('')

onMounted(async () => {
    if (!pluginQuery.value) return
    loading.value = true
    try {
        const resp = await axios.get(`${host}/Help/Get`, {params: {name: pluginQuery.value}})
        helpData.value = Array.isArray(resp.data) ? resp.data : []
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
    font-family: 'Torus', 'PingFang SC', 'Microsoft YaHei', sans-serif;
}

.help-header {
    display: flex;
    align-items: flex-end;
    justify-content: space-between;
    gap: 16px;
}

.eyebrow {
    font-family: 'Torus', sans-serif;
    font-size: 14px;
    font-weight: 800;
    letter-spacing: 0.26em;
    color: rgba(255, 255, 255, 0.52);
}

.title-row {
    margin-top: 8px;
    display: flex;
    align-items: center;
    gap: 14px;
}

h1 {
    font-family: 'Microsoft YaHei', 'PingFang SC', sans-serif;
    font-size: 36px;
    line-height: 1.15;
    font-weight: 900;
    letter-spacing: 0.02em;
    text-shadow: 0 3px 10px rgba(0, 0, 0, 0.45);
}

.version-chip {
    padding: 5px 14px;
    border-radius: 9999px;
    border: 1px solid rgba(94, 212, 255, 0.42);
    background: rgba(94, 212, 255, 0.14);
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
    color: rgba(235, 240, 255, 0.72);
    line-height: 1.5;
}

.subtitle code,
.help-footer code,
.state-box code {
    padding: 2px 7px;
    border-radius: 6px;
    background: rgba(255, 255, 255, 0.1);
    color: #8ee8ff;
    font-family: Consolas, ui-monospace, monospace;
    font-size: 14px;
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
    padding: 18px 20px;
    border-radius: 18px;
    background: rgba(7, 10, 24, 0.58);
    border: 1px solid rgba(255, 255, 255, 0.12);
    box-shadow: 0 10px 24px rgba(0, 0, 0, 0.24);
    overflow: hidden;
}

.module-card::before {
    content: '';
    position: absolute;
    left: 0;
    top: 16px;
    bottom: 16px;
    width: 4px;
    border-radius: 9999px;
    background: var(--card-accent, #5ed4ff);
}

.module-head {
    display: flex;
    align-items: baseline;
    gap: 10px;
    margin-bottom: 12px;
    padding-bottom: 10px;
    border-bottom: 1px solid rgba(255, 255, 255, 0.08);
}

.module-tag {
    font-family: 'Torus', sans-serif;
    font-size: 12px;
    font-weight: 900;
    letter-spacing: 0.12em;
    color: var(--card-accent, #5ed4ff);
    white-space: nowrap;
}

.module-head h2 {
    font-family: 'Microsoft YaHei', 'PingFang SC', sans-serif;
    font-size: 18px;
    font-weight: 900;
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
    padding: 2px 8px;
    border-radius: 7px;
    background: rgba(255, 255, 255, 0.09);
    border: 1px solid rgba(255, 255, 255, 0.12);
    color: #ffd57e;
    font-family: Consolas, 'Microsoft YaHei', monospace;
    font-size: 14px;
    font-weight: 700;
    white-space: nowrap;
}

.cmd-desc {
    min-width: 0;
    font-size: 14px;
    color: rgba(238, 242, 255, 0.84);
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
    color: rgba(235, 240, 255, 0.56);
}

.help-footer strong {
    font-family: 'Torus', sans-serif;
    letter-spacing: 0.22em;
    color: rgba(255, 255, 255, 0.48);
    white-space: nowrap;
}

/* Mobile web responsiveness (320px-768px).
   Uses min-width: 200px so Puppeteer's 1x1 fullPage Bot screenshot stays locked at 960px 2-column. */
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

    .help-header {
        flex-direction: column;
        align-items: flex-start;
        gap: 10px;
    }

    .eyebrow {
        font-size: 12px;
        letter-spacing: 0.18em;
    }

    .title-row {
        flex-wrap: wrap;
        gap: 8px 10px;
    }

    h1 {
        font-size: 26px;
        word-break: break-word;
    }

    .version-chip {
        font-size: 11px;
        padding: 3px 10px;
    }

    .subtitle {
        font-size: 13px;
        line-height: 1.6;
        word-break: break-word;
    }

    .subtitle code,
    .help-footer code,
    .state-box code {
        font-size: 12px;
        padding: 1px 6px;
    }

    .overview-grid {
        margin-top: 18px;
        grid-template-columns: 1fr;
        gap: 12px;
    }

    .module-card {
        padding: 14px 14px 14px 16px;
        border-radius: 14px;
    }

    .module-head {
        flex-wrap: wrap;
        gap: 4px 8px;
        margin-bottom: 10px;
        padding-bottom: 8px;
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
        word-break: break-word;
    }

    .cmd-desc {
        font-size: 13px;
        line-height: 1.5;
        word-break: break-word;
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
