import type { Ref } from 'vue'
import { showComponentDialog } from 'src/utils/dialog'
import type { InboxTemplateContext, InboxTemplateOption } from './inboxTemplateApi'
import TemplatePreviewDialog from './TemplatePreviewDialog.vue'

/** Opens a preview using current edits when the row is the selected template. */
export function useInboxTemplatePreview(
  context: InboxTemplateContext,
  selectedPreview: Readonly<Ref<{ id: number, html: string } | undefined>>
) {
  async function onPreview(template: InboxTemplateOption) {
    const selected = selectedPreview.value
    const renderedHtml = selected?.id === template.id ? selected.html : undefined
    await showComponentDialog(TemplatePreviewDialog, { template, context, renderedHtml })
  }

  return { onPreview }
}
