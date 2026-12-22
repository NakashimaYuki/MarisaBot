<template>
    <div v-if="ready" class="render-root">
        <year-summary-poster v-if="errMsg === ''" :draft="draft" :all-plates="allPlates" :interactive="false"/>
        <div v-else class="render-error">{{ errMsg }}</div>
    </div>
</template>

<script setup lang="ts">
import {onMounted, onUnmounted, ref} from 'vue'
import axios from 'axios'
import {useRoute} from 'vue-router'
import {context_get} from '@/GlobalVars'
import YearSummaryPoster from '@/components/maimai/partial/YearSummaryPoster.vue'
import {
    buildStaticPlateCatalog,
    createDemoDraft,
    createEmptyDraft,
    YearSummaryDraft,
} from '@/components/maimai/utils/year_summary_t'

const route = useRoute()
const draft = ref<YearSummaryDraft>(createEmptyDraft())
const allPlates = buildStaticPlateCatalog()
const errMsg = ref('')
const ready = ref(false)

async function load() {
    if (route.query.demo === '1') {
        draft.value = createDemoDraft()
        ready.value = true
        return
    }

    const id = route.query.id
    if (!id) {
        errMsg.value = '缺少渲染参数 id'
        ready.value = true
        return
    }

    try {
        const res = await axios.get(context_get, {params: {id, name: 'summary2026'}})
        const parsed = typeof res.data === 'string' ? JSON.parse(res.data) : res.data
        draft.value = {...createEmptyDraft(), ...parsed}
    } catch (e) {
        errMsg.value = e instanceof Error ? e.message : '加载版本总结数据失败'
    } finally {
        ready.value = true
    }
}

let previousHtmlLang = ''

onMounted(() => {
    previousHtmlLang = document.documentElement.lang
    document.documentElement.lang = 'zh-CN'
})

onUnmounted(() => {
    document.documentElement.lang = previousHtmlLang
})

load()
</script>

<style scoped>
.render-root {
    width: 1080px;
    min-width: 1080px;
}

.render-error {
    width: 1080px;
    height: 480px;
    display: flex;
    align-items: center;
    justify-content: center;
    background: #161b2e;
    color: #fff;
    font-size: 28px;
    font-weight: 700;
    padding: 40px;
}
</style>
