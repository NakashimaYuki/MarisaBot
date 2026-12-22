<template>
    <div :style="{ marginLeft: depth ? '28px' : undefined }">
        <div class="help-node">
            <div class="node-row">
                <span v-if="section.cmd.length" class="node-cmds">
                    <template v-for="(c, ci) in section.cmd" :key="ci">
                        <span v-if="ci" class="node-sep">|</span>
                        <code class="node-cmd">{{ c }}</code>
                    </template>
                </span>
                <span v-if="section.cmd.length" class="node-dash">—</span>
                <span class="node-doc" v-html="renderDoc(section.doc)"></span>
                <span v-if="section.param" class="node-param">
                    <span class="param-label">参数：</span>
                    <span class="param-text" v-html="renderDoc(section.param)"></span>
                </span>
            </div>
        </div>
        <div v-if="section.sub.length" class="node-children">
            <HelpSection v-for="(child, i) in section.sub" :key="i" :section="child" :depth="depth + 1" />
        </div>
    </div>
</template>

<script setup lang="ts">
import {renderDoc} from '@/components/help/render'

interface HelpNode {
    cmd: string[]
    doc: string
    param?: string
    sub: HelpNode[]
}

defineProps<{
    section: HelpNode
    depth: number
}>()
</script>

<style scoped lang="postcss">
.help-node {
    padding: 11px 16px;
    border-radius: 12px;
    background: rgba(7, 10, 24, 0.54);
    border: 1px solid rgba(255, 255, 255, 0.11);
    margin-top: 6px;
}

.node-row {
    display: flex;
    flex-wrap: wrap;
    align-items: baseline;
    gap: 6px 10px;
    font-size: 15px;
    line-height: 1.5;
}

.node-cmds {
    display: inline-flex;
    flex-wrap: wrap;
    align-items: baseline;
    gap: 4px;
}

.node-cmd {
    padding: 1px 7px;
    border-radius: 6px;
    background: rgba(245, 196, 81, 0.14);
    border: 1px solid rgba(245, 196, 81, 0.34);
    color: #ffd57e;
    font-family: Consolas, 'Microsoft YaHei', monospace;
    font-size: 14px;
    font-weight: 700;
    white-space: nowrap;
}

.node-sep {
    color: rgba(255, 255, 255, 0.32);
    margin: 0 2px;
}

.node-dash {
    color: rgba(255, 255, 255, 0.36);
}

.node-doc {
    color: rgba(240, 244, 255, 0.9);
    word-break: break-word;
}

.node-param {
    margin-left: auto;
    display: inline-flex;
    align-items: baseline;
    gap: 4px;
    max-width: 100%;
    color: #fbbf24;
    font-size: 14px;
}

.param-label {
    flex-shrink: 0;
    opacity: 0.85;
}

.param-text {
    word-break: break-word;
    text-align: right;
}

.node-children {
    margin-top: 2px;
}

@media (min-width: 200px) and (max-width: 768px) {
    .help-node {
        padding: 10px 12px;
    }

    .node-row {
        font-size: 13px;
        gap: 4px 6px;
    }

    .node-cmd {
        font-size: 12px;
        white-space: normal;
        word-break: break-word;
    }

    .node-param {
        margin-left: 0;
        width: 100%;
        font-size: 12px;
    }

    .param-text {
        text-align: left;
    }
}
</style>
