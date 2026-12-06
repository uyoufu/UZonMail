<template>
  <q-menu v-model="qMenuModel" :context-menu="!openOnClick" :auto-close="!openOnClick"
    transition-show="scale" transition-hide="rotate"
    @before-show="beforeContextMenuShow" @before-hide="onMenuBeforeHide">
    <q-list dense style="overflow: hidden;">
      <q-item v-for="(item, index) in contextItems" :key="item.name" clickable :disable="item.disabled"
        @click="onMenuItemClick(item)"
        :class="getItemClass(item, index)" dense class="active-item">
        <div class="row justify-start items-center">
          <q-icon v-if="item.icon" :color="item.color" :name="item.icon" class="q-mr-sm"></q-icon>
          <q-item-section>
            <template v-if="item.caption">
              <q-item-label :lines="1">{{ item.label }}</q-item-label>
              <q-item-label caption>{{ item.caption }}</q-item-label>
            </template>
            <template v-else>{{ item.label }}</template>
          </q-item-section>
        </div>
        <AsyncTooltip :tooltip="getTooltip(item)" :color="item.color" anchor="center right" self="center left" />
      </q-item>
    </q-list>
  </q-menu>
</template>

<script lang="ts" setup generic="TContextValue extends object = Record<string, unknown>">
import AsyncTooltip from 'src/components/asyncTooltip/AsyncTooltip.vue'

import { ContextMenuWhen, type IActionContext, type IContextMenuItem } from './types'

const props = defineProps<{
  items: IContextMenuItem<TContextValue>[]
  value?: TContextValue
  targetClass?: string
  openOnClick?: boolean
}>()

const qMenuModel = defineModel<boolean>({ default: false })
const selectedValues = defineModel<TContextValue[]>('selectedValues', {
  default: () => []
})

function getContextValue(): TContextValue {
  if (props.value) return props.value
  // 表头菜单允许省略 value；空对象用于保持既有的无上下文调用行为。
  // eslint-disable-next-line @typescript-eslint/no-unnecessary-type-assertion
  return {} as TContextValue
}

function getTooltip(contextItem: IContextMenuItem<TContextValue>) {
  const tooltip = contextItem.tooltip
  if (typeof tooltip !== 'function') return tooltip
  return () => tooltip(getContextValue())
}

// 对定义进行处理
const colors = ['primary', 'secondary', 'accent']
const contextItems = computed(() => {
  // 如果有 vif,则执行 vif 判断是否显示
  const results = props.items
    .filter(x => {
      if (!x.when || x.when === ContextMenuWhen.any
      ) return true
      if (x.when === ContextMenuWhen.onlyMulti) return selectedValues.value.length > 1

      // 当没有选中时，默认是当前项，因此也当成 1 项
      return selectedValues.value.length <= 1
    }) // 按 when 过滤
    .filter(x => !x.vif || x.vif(getContextValue())) // 按 vif 过滤
  // 对结果赋予颜色
  results.forEach((item, index) => {
    if (item.color) return

    // 若没有颜色，则挑选与前后不一样的颜色
    const colorsTemp: (string | undefined)[] = []
    if (index > 0) colorsTemp.push(results[index - 1]?.color)
    if (index < results.length - 1) colorsTemp.push(results[index + 1]?.color)
    item.color = colors.find(x => !colorsTemp.includes(x))
  })
  return results
})

// 获取菜单项显示样式
function getItemClass(contextItem: IContextMenuItem<TContextValue>, index: number) {
  if (contextItem.color) return `text-${contextItem.color}`
  const colors = ['text-primary', 'text-secondary', 'text-accent']
  return colors[index % 3]
}

// #region 菜单的显示和样式控制
const targetRowElement = ref<Element | null>(null)
// 递归向上查找，判断元素是否包含指定的class
function hasClass(element: Element, className: string) {
  if (element.classList.contains(className)) return true
  if (element.parentElement) return hasClass(element.parentElement, className)
  return false
}
function beforeContextMenuShow(evt?: Event) {
  const target = evt?.target
  if (!(target instanceof Element)) return
  const trElement = getTableRowElement(target)
  if (trElement) {
    trElement.classList.add('table-row__keep-hover')
    targetRowElement.value = trElement
  }

  // 没有目标类时，不进行控制
  if (props.targetClass && hasClass(target, props.targetClass)) {
    qMenuModel.value = false
  }
}

// 获取表格行元素
function getTableRowElement(element: Element | null) {
  if (!element) return
  // 判断 element 是否是行
  if (element.tagName.toLowerCase() === 'tr') return element
  return getTableRowElement(element.parentElement)
}

function onMenuBeforeHide() {
  // 移除样式 .table-row__keep-hover
  if (targetRowElement.value) {
    targetRowElement.value.classList.remove('table-row__keep-hover')
    targetRowElement.value = null
  }
}
// #endregion

// #region 执行菜单命令
async function onMenuItemClick(item: IContextMenuItem<TContextValue>) {
  // 其它菜单设置成不可点击
  // 当前菜单增加执行动画
  try {
    if (item.closeOnClick) qMenuModel.value = false
    // 开始执行
    if (typeof item.onClick === 'function') {
      const contextValue = getContextValue()
      const targetValues = selectedValues.value.length > 0 ? selectedValues.value : [contextValue]
      const actionContext: IActionContext<TContextValue> = {
        targetValues,
        clearSelection: () => selectedValues.value = []
      }
      const result = await item.onClick(contextValue, actionContext)
      if (result === false || item.closeOnClick) return
    }
    onMenuBeforeHide()
    // 关闭菜单
    qMenuModel.value = false
  } catch {
    // 异常时，不关闭菜单
  } finally {
    // 重置所有的动画状态
  }
}
// #endregion
</script>

<style lang="scss" scoped>
.active-item {
  scale: 1;
  transition: scale 0.3s;

  &:hover {
    // 放大
    scale: 1.1;
  }
}
</style>
