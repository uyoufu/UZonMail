<template>
  <section class="mail-reply-editor q-pa-sm" :class="{ 'mail-reply-editor--full': fullHeight }">
    <div class="mail-reply-editor__header row items-center q-gutter-sm q-mb-sm">
      <div class="mail-subject row items-center no-wrap min-width-0">
        <slot name="before-subject" />
        <q-input v-model="subject" dense outlined hide-bottom-space class="col min-width-0"
          :label="t('pages.receivingManagement.subject')" />
      </div>
      <div class="row items-center mail-actions"><slot name="actions" /></div>
    </div>

    <div class="mail-reply-editor__content relative-position">
      <q-editor ref="editorRef" v-model="htmlBody" :min-height="fullHeight ? '0' : '110px'"
        :placeholder="t('pages.receivingManagement.writeReply')" :toolbar="editorToolbar" />
      <CommonBtn icon="send" class="mail-reply-editor__send" :loading="isSending"
        :disable="sendDisabled" :tooltip="sendTooltip ?? t('pages.receivingManagement.send')" @click="emit('submit')" />
    </div>
  </section>
</template>

<script setup lang="ts">
import type { QEditor } from 'quasar'
import CommonBtn from 'src/components/buttons/CommonBtn.vue'
import { useI18n } from 'vue-i18n'

defineProps<{
  isSending: boolean
  /** Prevents submission while the caller cannot resolve a destination. */
  sendDisabled?: boolean
  /** Optional recipient preview for the send button. */
  sendTooltip?: string[]
  /** Fills the height available inside a column flex container. */
  fullHeight?: boolean
}>()
const emit = defineEmits<{
  submit: []
}>()
const subject = defineModel<string>('subject', { required: true })
const htmlBody = defineModel<string>('htmlBody', { required: true })
const { t } = useI18n()
const editorRef = ref<QEditor>()
const editorToolbar = [['bold', 'italic', 'underline'], ['unordered', 'ordered'], ['link'], ['undo', 'redo']]

function focus(): void {
  editorRef.value?.focus()
}

function insertHtml(html: string): void {
  editorRef.value?.runCmd('insertHTML', html)
}

function captureInsertionPoint(): (() => void) | undefined {
  const root = editorRef.value?.getContentEl()
  const selection = window.getSelection()
  if (!root || !selection?.rangeCount || !root.contains(selection.anchorNode)) return
  const range = selection.getRangeAt(0).cloneRange()
  return () => {
    if (!root.contains(range.commonAncestorContainer)) return
    focus()
    selection.removeAllRanges()
    selection.addRange(range)
  }
}

defineExpose({ focus, insertHtml, captureInsertionPoint })
</script>

<style lang="scss" scoped>
.mail-reply-editor { min-width: 0; container-type: inline-size; }
.mail-actions { min-width: 0; gap: 4px; }
.mail-subject { flex: 1 1 180px; }
.mail-reply-editor--full {
  overflow: hidden;

  &,
  .mail-reply-editor__content,
  :deep(.q-editor) {
    display: flex;
    flex-direction: column;
    flex: 1 1 0;
    min-height: 0;
  }

  .mail-reply-editor__header,
  :deep(.q-editor__toolbars-container) {
    flex: 0 0 auto;
  }

  :deep(.q-editor__content) {
    flex: 1 1 0;
    overflow: auto;
  }
}
@container (max-width: 480px) {
  .mail-subject { flex-basis: calc(100% - 8px); }
}
.mail-reply-editor__content :deep(.q-editor__content) {
  padding-right: 52px;
  padding-bottom: 52px;
}

.mail-reply-editor__send {
  position: absolute;
  right: 12px;
  bottom: 12px;
  z-index: 1;
}
</style>
