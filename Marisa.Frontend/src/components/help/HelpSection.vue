<template>
    <div class="help-branch" :class="{root: depth === 0, nested: depth >= 2}">
        <div class="help-node">
            <div v-if="section.cmd.length" class="node-cmds">
                <code v-for="(cmd, i) in section.cmd" :key="i" class="node-cmd">{{ cmd }}</code>
            </div>
            <div class="node-content">
                <span v-if="section.doc" class="node-doc" v-html="renderDoc(section.doc)"></span>
                <span v-if="section.param" class="node-param">
                    <span class="param-label">参数</span>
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
.help-branch {
    --indent: 28px;
    --line: #687695;
    --cmd-size: 14px;
    min-width: 0;
    word-break: normal;
    overflow-wrap: break-word;
}

.root {
    --cmd-size: 15px;
}

.nested {
    --indent: 24px;
    --line: #7587a7;
    --cmd-size: 13px;
}

.node-children > .help-branch {
    position: relative;
    margin-left: var(--indent);
    padding-top: 6px;
}

/* 弯头固定在首行命令中心，只有后面还有兄弟节点时才延续纵线。 */
.node-children > .help-branch::after,
.node-children > .help-branch:not(:last-child)::before {
    content: '';
    position: absolute;
    left: calc(var(--indent) / -2);
    border-left: 1px solid var(--line);
}

.node-children > .help-branch::after {
    top: 0;
    width: calc(var(--indent) / 2);
    height: 29px;
    border-bottom: 1px solid var(--line);
    border-bottom-left-radius: 6px;
}

.node-children > .help-branch:not(:last-child)::before {
    top: 23px;
    bottom: 0;
}

.help-node {
    display: grid;
    grid-template-columns: 196px minmax(0, 1fr);
    gap: 5px 14px;
    align-items: start;
    padding: 9px 14px;
    border-radius: 12px;
    border: 1px solid rgb(255 255 255 / 12%);
    background: rgb(10 13 30 / 72%);
    font-size: 15px;
    line-height: 1.5;
}

.root > .help-node {
    padding-block: 13px;
    background: linear-gradient(110deg, rgb(94 212 255 / 13%), transparent 70%), rgb(10 13 30 / 76%);
    border-color: rgb(135 219 255 / 34%);
}

.nested > .help-node {
    background: rgb(10 13 30 / 45%);
    border-color: rgb(255 255 255 / 9%);
    font-size: 14px;
}

.node-cmds {
    display: flex;
    flex-wrap: wrap;
    gap: 5px;
    min-width: 0;
}

.node-cmd {
    max-width: 100%;
    padding: 1px 7px;
    border-radius: 6px;
    background: rgb(245 196 81 / 12%);
    border: 1px solid rgb(245 196 81 / 26%);
    color: #ffd57e;
    font: 700 var(--cmd-size)/21px Consolas, ui-monospace, 'Microsoft YaHei', 'PingFang SC', monospace;
}

.node-content {
    display: flex;
    flex-wrap: wrap;
    align-items: baseline;
    gap: 5px 16px;
    min-width: 0;
    padding-block: 1px;
}

.node-content:only-child {
    grid-column: 1 / -1;
}

.node-doc {
    flex: 1 1 auto;
    min-width: 0;
    color: #e1e6f5;
}

.node-param {
    display: grid;
    grid-template-columns: max-content minmax(0, 1fr);
    align-items: baseline;
    gap: 6px;
    min-width: 0;
    max-width: 100%;
    font-size: 14px;
}

.param-label {
    padding: 0 5px;
    border-radius: 5px;
    background: rgb(245 196 81 / 9%);
    font-size: 12px;
    color: #e8c782;
}

.param-text {
    min-width: 0;
    color: #a2e7fa;
    text-align: left;
}

.node-doc :deep(.text-cyan-400),
.param-text :deep(.text-cyan-400) {
    display: inline-block;
    max-width: 100%;
    margin-block: 1px;
    padding: 0 5px;
    border-radius: 4px;
    background: rgb(94 212 255 / 9%);
    color: #93e7ff;
    font: 700 14px/1.45 Consolas, ui-monospace, 'Microsoft YaHei', 'PingFang SC', monospace;
    white-space: normal;
    overflow-wrap: anywhere;
}

.node-doc :deep(.font-bold.text-white),
.param-text :deep(.font-bold.text-white) {
    color: #fff;
    font-weight: 700;
}

@media (min-width: 200px) and (max-width: 768px) {
    .help-branch {
        --indent: 16px;
        --cmd-size: 13px;
    }

    .help-node {
        grid-template-columns: minmax(0, 1fr);
        padding-inline: 9px;
        font-size: 14px;
    }

    .node-param {
        width: 100%;
        font-size: 13px;
    }
}
</style>
