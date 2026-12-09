<template>
  <view class='detail-page' :class="{ ispc: $deviceInfo.is_pc, ismobile: !$deviceInfo.is_pc }" :style="$deviceInfo.is_pc ? {'--detail-grid-columns': detailGridColumns} : null">
    <view v-if="!is_props"><uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar v-if='!readOnlyCondition' :border="false" title="配置页面" @clickRight="showCustomerButtons" :rightIcon="hasVisibleCustomerButtons ? 'more-filled' : ''"></uni-nav-bar><uni-nav-bar left-icon="left" @clickLeft="$yzp.back" fixed statusBar v-else :border="false" title="配置页面"></uni-nav-bar></view>
    <view class="base-info" type='line'>
      <view class='section-view yzp-detail-section' :aria-busy="detailLoadState === 'loading' ? 'true' : undefined">
        <view v-if="detailLoadState === 'loading'" class="yzp-detail-skeleton" role="status" aria-label="正在加载详情">
          <view v-for='(span, index) in [1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1]' :key='index' class='yzp-detail-skeleton__field' :style="$deviceInfo.is_pc ? {gridColumn: 'span ' + span} : null" aria-hidden='true'><view class='yzp-detail-skeleton__bar' /><view class='yzp-detail-skeleton__bar' /></view>
        </view>
        <view v-else-if="detailLoadState === 'error'" class="yzp-detail-load-error" role="alert">
          <text>{{ detailLoadError }}</text>
          <button type="default" size="mini" @click="retryDetailLoad">重新加载</button>
        </view>
        <uni-forms ref='entityForm' v-show="detailLoadState === 'ready'" :modelValue='entity' :rules="entity_rules" label-width="96px">
          <uni-forms-item label='id' name='id'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!idReadOnly' v-model='entity.id'    /><text v-if='idReadOnly'>{{entity.id}}</text>
</uni-forms-item>
<uni-forms-item label='所属后台' name='yzAdminTypeId'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='yzAdminTypeIdReadOnly'>{{readonlyDisplayText(entity.yzAdminTypeName)}}</text><template v-if='!yzAdminTypeIdReadOnly'><zxz-uni-data-select v-model='entity.yzAdminTypeId' :localdata='yz_admin_type_list' filterable :disabled='yzAdminTypeIdReadOnly' dataKey='name' dataValue='id' remote :key="'original-options-2200000000000000105-'+originalRemoteOptions['2200000000000000105'].revision" :remote-selected="originalRemoteOptions['2200000000000000105'].selected" :remote-loading="originalRemoteOptions['2200000000000000105'].loading" :remote-has-more="originalRemoteOptions['2200000000000000105'].hasMore" @open="openOriginalRemoteOptions('2200000000000000105')" @inputChange="searchOriginalRemoteOptions('2200000000000000105',$event)" @loadMore="moreOriginalRemoteOptions('2200000000000000105')" @change='yzAdminTypeIdDetailChange' /></template>
</uni-forms-item>
<uni-forms-item label='名称' name='name' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!nameReadOnly' v-model='entity.name' maxlength='50'   /><text v-if='nameReadOnly'>{{entity.name}}</text>
</uni-forms-item>
<uni-forms-item label='表名' name='configTableTableName'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!configTableTableNameReadOnly' v-model='entity.configTableTableName' maxlength='50'   /><text v-if='configTableTableNameReadOnly'>{{entity.configTableTableName}}</text>
</uni-forms-item>
<uni-forms-item label='order_by' name='orderBy'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!orderByReadOnly' v-model='entity.orderBy' maxlength='500'   /><text v-if='orderByReadOnly'>{{entity.orderBy}}</text>
</uni-forms-item>
<uni-forms-item label='Where' name='whereSql'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!whereSqlReadOnly' type='textarea' maxlength='-1' v-model='entity.whereSql' />
<text v-else style='max-width: 100%; white-space: pre-wrap; overflow-wrap: anywhere;'>{{entity.whereSql}}</text>
</uni-forms-item>
<uni-forms-item label='配置表' name='configTableId' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='configTableIdReadOnly'>{{readonlyDisplayText(entity.configTableName)}}</text><template v-if='!configTableIdReadOnly'><zxz-uni-data-select v-model='entity.configTableId' :localdata='config_table_list' filterable :disabled='configTableIdReadOnly' dataKey='name' dataValue='id' remote :key="'original-options-1671100304320462849-'+originalRemoteOptions['1671100304320462849'].revision" :remote-selected="originalRemoteOptions['1671100304320462849'].selected" :remote-loading="originalRemoteOptions['1671100304320462849'].loading" :remote-has-more="originalRemoteOptions['1671100304320462849'].hasMore" @open="openOriginalRemoteOptions('1671100304320462849')" @inputChange="searchOriginalRemoteOptions('1671100304320462849',$event)" @loadMore="moreOriginalRemoteOptions('1671100304320462849')" @change='configTableIdDetailChange' /></template>
</uni-forms-item>
<uni-forms-item label='精确数据管理匹配字段' name='exactDataManageMatchField'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!exactDataManageMatchFieldReadOnly' v-model='entity.exactDataManageMatchField' maxlength='50'   /><text v-if='exactDataManageMatchFieldReadOnly'>{{entity.exactDataManageMatchField}}</text>
<view class='input-tips'>用于精确数据管理时，当前视图参与匹配的数据字段名</view>
</uni-forms-item>
<uni-forms-item label='page_size' name='pageSize'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!pageSizeReadOnly' v-model='entity.pageSize'  type='number'  /><text v-if='pageSizeReadOnly'>{{entity.pageSize}}</text>
</uni-forms-item>
<uni-forms-item label='is_edit' name='isEdit'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isEditReadOnly'>{{(($checkboxRange || [])[entity.isEdit==null?0:entity.isEdit] || {}).text || ''}}</text><template v-if='!isEditReadOnly'><uni-data-checkbox :disabled='isEditReadOnly' v-model='entity.isEdit' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='is_new' name='isNew'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isNewReadOnly'>{{(($checkboxRange || [])[entity.isNew==null?0:entity.isNew] || {}).text || ''}}</text><template v-if='!isNewReadOnly'><uni-data-checkbox :disabled='isNewReadOnly' v-model='entity.isNew' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='is_update' name='isUpdate'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isUpdateReadOnly'>{{(($checkboxRange || [])[entity.isUpdate==null?0:entity.isUpdate] || {}).text || ''}}</text><template v-if='!isUpdateReadOnly'><uni-data-checkbox :disabled='isUpdateReadOnly' v-model='entity.isUpdate' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='is_delete' name='isDelete'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isDeleteReadOnly'>{{(($checkboxRange || [])[entity.isDelete==null?0:entity.isDelete] || {}).text || ''}}</text><template v-if='!isDeleteReadOnly'><uni-data-checkbox :disabled='isDeleteReadOnly' v-model='entity.isDelete' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='is_search' name='isSearch'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isSearchReadOnly'>{{(($checkboxRange || [])[entity.isSearch==null?0:entity.isSearch] || {}).text || ''}}</text><template v-if='!isSearchReadOnly'><uni-data-checkbox :disabled='isSearchReadOnly' v-model='entity.isSearch' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='is_sum' name='isSum'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isSumReadOnly'>{{(($checkboxRange || [])[entity.isSum==null?0:entity.isSum] || {}).text || ''}}</text><template v-if='!isSumReadOnly'><uni-data-checkbox :disabled='isSumReadOnly' v-model='entity.isSum' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='is_batch_delete' name='isBatchDelete'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isBatchDeleteReadOnly'>{{(($checkboxRange || [])[entity.isBatchDelete==null?0:entity.isBatchDelete] || {}).text || ''}}</text><template v-if='!isBatchDeleteReadOnly'><uni-data-checkbox :disabled='isBatchDeleteReadOnly' v-model='entity.isBatchDelete' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='is_import' name='isImport'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isImportReadOnly'>{{(($checkboxRange || [])[entity.isImport==null?0:entity.isImport] || {}).text || ''}}</text><template v-if='!isImportReadOnly'><uni-data-checkbox :disabled='isImportReadOnly' v-model='entity.isImport' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='is_export' name='isExport'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isExportReadOnly'>{{(($checkboxRange || [])[entity.isExport==null?0:entity.isExport] || {}).text || ''}}</text><template v-if='!isExportReadOnly'><uni-data-checkbox :disabled='isExportReadOnly' v-model='entity.isExport' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='is_multi_select' name='isMultiSelect'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isMultiSelectReadOnly'>{{(($checkboxRange || [])[entity.isMultiSelect==null?0:entity.isMultiSelect] || {}).text || ''}}</text><template v-if='!isMultiSelectReadOnly'><uni-data-checkbox :disabled='isMultiSelectReadOnly' v-model='entity.isMultiSelect' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='is_export_edit' name='isExportEdit'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isExportEditReadOnly'>{{(($checkboxRange || [])[entity.isExportEdit==null?0:entity.isExportEdit] || {}).text || ''}}</text><template v-if='!isExportEditReadOnly'><uni-data-checkbox :disabled='isExportEditReadOnly' v-model='entity.isExportEdit' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='export_method' name='exportMethod'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!exportMethodReadOnly' v-model='entity.exportMethod' maxlength='50'   /><text v-if='exportMethodReadOnly'>{{entity.exportMethod}}</text>
</uni-forms-item>
<uni-forms-item label='复制方法' name='isCopy'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isCopyReadOnly'>{{(($checkboxRange || [])[entity.isCopy==null?0:entity.isCopy] || {}).text || ''}}</text><template v-if='!isCopyReadOnly'><uni-data-checkbox :disabled='isCopyReadOnly' v-model='entity.isCopy' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='read_only_condition' name='readOnlyCondition'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!readOnlyConditionReadOnly' v-model='entity.readOnlyCondition' maxlength='50'   /><text v-if='readOnlyConditionReadOnly'>{{entity.readOnlyCondition}}</text>
</uni-forms-item>
<uni-forms-item label='import_method' name='importMethod'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!importMethodReadOnly' v-model='entity.importMethod' maxlength='50'   /><text v-if='importMethodReadOnly'>{{entity.importMethod}}</text>
</uni-forms-item>
<uni-forms-item label='button_visible' name='buttonVisible'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!buttonVisibleReadOnly' v-model='entity.buttonVisible' maxlength='50'   /><text v-if='buttonVisibleReadOnly'>{{entity.buttonVisible}}</text>
</uni-forms-item>
<uni-forms-item label='is_after_add' name='isAfterAdd'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isAfterAddReadOnly'>{{(($checkboxRange || [])[entity.isAfterAdd==null?0:entity.isAfterAdd] || {}).text || ''}}</text><template v-if='!isAfterAddReadOnly'><uni-data-checkbox :disabled='isAfterAddReadOnly' v-model='entity.isAfterAdd' :localdata='$checkboxRange' /></template>
<view class='input-tips'>仅 v7：控制页面写入钩子；v8 写入规则统一由 Service 生命周期执行，与本开关无关。</view>
</uni-forms-item>
<uni-forms-item label='is_after_save' name='isAfterSave'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isAfterSaveReadOnly'>{{(($checkboxRange || [])[entity.isAfterSave==null?0:entity.isAfterSave] || {}).text || ''}}</text><template v-if='!isAfterSaveReadOnly'><uni-data-checkbox :disabled='isAfterSaveReadOnly' v-model='entity.isAfterSave' :localdata='$checkboxRange' /></template>
<view class='input-tips'>仅 v7：控制页面写入钩子；v8 写入规则统一由 Service 生命周期执行，与本开关无关。</view>
</uni-forms-item>
<uni-forms-item label='is_before_save' name='isBeforeSave'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isBeforeSaveReadOnly'>{{(($checkboxRange || [])[entity.isBeforeSave==null?0:entity.isBeforeSave] || {}).text || ''}}</text><template v-if='!isBeforeSaveReadOnly'><uni-data-checkbox :disabled='isBeforeSaveReadOnly' v-model='entity.isBeforeSave' :localdata='$checkboxRange' /></template>
<view class='input-tips'>仅 v7：控制页面写入钩子；v8 写入规则统一由 Service 生命周期执行，与本开关无关。</view>
</uni-forms-item>
<uni-forms-item label='子模块位置' name='childPlace'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='childPlaceReadOnly'>{{entity.childPlaceShow}}</text><template v-if='!childPlaceReadOnly'><uni-data-checkbox :disabled='childPlaceReadOnly' v-model='entity.childPlace' :localdata='childPlaceRange' /></template>
</uni-forms-item>
<uni-forms-item label='is_after_delete' name='isAfterDelete'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isAfterDeleteReadOnly'>{{(($checkboxRange || [])[entity.isAfterDelete==null?0:entity.isAfterDelete] || {}).text || ''}}</text><template v-if='!isAfterDeleteReadOnly'><uni-data-checkbox :disabled='isAfterDeleteReadOnly' v-model='entity.isAfterDelete' :localdata='$checkboxRange' /></template>
<view class='input-tips'>仅 v7：控制页面写入钩子；v8 写入规则统一由 Service 生命周期执行，与本开关无关。</view>
</uni-forms-item>
<uni-forms-item label='is_repeat_pwd' name='isRepeatPwd'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isRepeatPwdReadOnly'>{{(($checkboxRange || [])[entity.isRepeatPwd==null?0:entity.isRepeatPwd] || {}).text || ''}}</text><template v-if='!isRepeatPwdReadOnly'><uni-data-checkbox :disabled='isRepeatPwdReadOnly' v-model='entity.isRepeatPwd' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='save_auto_close' name='saveAutoClose'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!saveAutoCloseReadOnly' v-model='entity.saveAutoClose' maxlength='50'   /><text v-if='saveAutoCloseReadOnly'>{{entity.saveAutoClose}}</text>
</uni-forms-item>
<uni-forms-item label='child_style' name='childStyle'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!childStyleReadOnly' v-model='entity.childStyle' maxlength='50'   /><text v-if='childStyleReadOnly'>{{entity.childStyle}}</text>
</uni-forms-item>
<uni-forms-item label='is_before_delete' name='isBeforeDelete'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isBeforeDeleteReadOnly'>{{(($checkboxRange || [])[entity.isBeforeDelete==null?0:entity.isBeforeDelete] || {}).text || ''}}</text><template v-if='!isBeforeDeleteReadOnly'><uni-data-checkbox :disabled='isBeforeDeleteReadOnly' v-model='entity.isBeforeDelete' :localdata='$checkboxRange' /></template>
<view class='input-tips'>仅 v7：控制页面写入钩子；v8 写入规则统一由 Service 生命周期执行，与本开关无关。</view>
</uni-forms-item>
<uni-forms-item label='config_table_name' name='configTableName'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!configTableNameReadOnly' v-model='entity.configTableName' maxlength='50'   /><text v-if='configTableNameReadOnly'>{{entity.configTableName}}</text>
</uni-forms-item>
<uni-forms-item label='自动隐藏' name='isAutoHide'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isAutoHideReadOnly'>{{(($checkboxRange || [])[entity.isAutoHide==null?0:entity.isAutoHide] || {}).text || ''}}</text><template v-if='!isAutoHideReadOnly'><uni-data-checkbox :disabled='isAutoHideReadOnly' v-model='entity.isAutoHide' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='列表页编辑' name='isListEdit'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isListEditReadOnly'>{{(($checkboxRange || [])[entity.isListEdit==null?0:entity.isListEdit] || {}).text || ''}}</text><template v-if='!isListEditReadOnly'><uni-data-checkbox :disabled='isListEditReadOnly' v-model='entity.isListEdit' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='parent_config_table_id' name='parentConfigTableId'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!parentConfigTableIdReadOnly' v-model='entity.parentConfigTableId'    /><text v-if='parentConfigTableIdReadOnly'>{{entity.parentConfigTableId}}</text>
</uni-forms-item>
<uni-forms-item label='parent_config_table_name' name='parentConfigTableName'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!parentConfigTableNameReadOnly' v-model='entity.parentConfigTableName' maxlength='50'   /><text v-if='parentConfigTableNameReadOnly'>{{entity.parentConfigTableName}}</text>
</uni-forms-item>
<uni-forms-item label='页面类型' name='type'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='typeReadOnly'>{{entity.typeShow}}</text><template v-if='!typeReadOnly'><uni-data-checkbox :disabled='typeReadOnly' v-model='entity.type' :localdata='typeRange' /></template>
</uni-forms-item>
<uni-forms-item label='列表页查询前' name='isBeforeQuery'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isBeforeQueryReadOnly'>{{(($checkboxRange || [])[entity.isBeforeQuery==null?0:entity.isBeforeQuery] || {}).text || ''}}</text><template v-if='!isBeforeQueryReadOnly'><uni-data-checkbox :disabled='isBeforeQueryReadOnly' v-model='entity.isBeforeQuery' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='parent_config_page_id' name='parentConfigPageId'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!parentConfigPageIdReadOnly' v-model='entity.parentConfigPageId'    /><text v-if='parentConfigPageIdReadOnly'>{{entity.parentConfigPageId}}</text>
</uni-forms-item>
<uni-forms-item label='详情页查询前' name='isBeforeGet'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isBeforeGetReadOnly'>{{(($checkboxRange || [])[entity.isBeforeGet==null?0:entity.isBeforeGet] || {}).text || ''}}</text><template v-if='!isBeforeGetReadOnly'><uni-data-checkbox :disabled='isBeforeGetReadOnly' v-model='entity.isBeforeGet' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='parent_config_page_name' name='parentConfigPageName'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!parentConfigPageNameReadOnly' v-model='entity.parentConfigPageName' maxlength='50'   /><text v-if='parentConfigPageNameReadOnly'>{{entity.parentConfigPageName}}</text>
</uni-forms-item>
<uni-forms-item label='不生成详情页' name='isNotGenerateDetailPage'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isNotGenerateDetailPageReadOnly'>{{(($checkboxRange || [])[entity.isNotGenerateDetailPage==null?0:entity.isNotGenerateDetailPage] || {}).text || ''}}</text><template v-if='!isNotGenerateDetailPageReadOnly'><uni-data-checkbox :disabled='isNotGenerateDetailPageReadOnly' v-model='entity.isNotGenerateDetailPage' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='yz_project_name' name='yzProjectName'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!yzProjectNameReadOnly' v-model='entity.yzProjectName' maxlength='50'   /><text v-if='yzProjectNameReadOnly'>{{entity.yzProjectName}}</text>
</uni-forms-item>
<uni-forms-item label='import_no' name='importNo'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!importNoReadOnly' v-model='entity.importNo' maxlength='45'   /><text v-if='importNoReadOnly'>{{entity.importNo}}</text>
</uni-forms-item>
<uni-forms-item label='移动端列表页样式' name='mobileListPageStyleType' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='mobileListPageStyleTypeReadOnly'>{{entity.mobileListPageStyleTypeShow}}</text><template v-if='!mobileListPageStyleTypeReadOnly'><uni-data-checkbox :disabled='mobileListPageStyleTypeReadOnly' v-model='entity.mobileListPageStyleType' :localdata='mobileListPageStyleTypeRange' /></template>
</uni-forms-item>
<uni-forms-item label='移动端详情页保存后自动返回列表页' name='isAutoBackOnMobileSave'  v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isAutoBackOnMobileSaveReadOnly'>{{(($checkboxRange || [])[entity.isAutoBackOnMobileSave==null?0:entity.isAutoBackOnMobileSave] || {}).text || ''}}</text><template v-if='!isAutoBackOnMobileSaveReadOnly'><uni-data-checkbox :disabled='isAutoBackOnMobileSaveReadOnly' v-model='entity.isAutoBackOnMobileSave' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='PC详情页每行列数' name='cols' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<uni-easyinput primaryColor="#0ab3ad" v-if='!colsReadOnly' v-model='entity.cols'  type='number'  /><text v-if='colsReadOnly'>{{entity.cols}}</text>
</uni-forms-item>
<uni-forms-item label='仅更新编辑页字段' name='isUpdateEditColumnsOnly' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='isUpdateEditColumnsOnlyReadOnly'>{{(($checkboxRange || [])[entity.isUpdateEditColumnsOnly==null?0:entity.isUpdateEditColumnsOnly] || {}).text || ''}}</text><template v-if='!isUpdateEditColumnsOnlyReadOnly'><uni-data-checkbox :disabled='isUpdateEditColumnsOnlyReadOnly' v-model='entity.isUpdateEditColumnsOnly' :localdata='$checkboxRange' /></template>
</uni-forms-item>
<uni-forms-item label='详情页按钮位置' name='detailPageButtonsPosition' required v-if='!loadEntitySuccess || $yzp.isColumnVisible({visibleCondition: &quot;&quot;}, entity)'>
<text v-if='detailPageButtonsPositionReadOnly'>{{entity.detailPageButtonsPositionShow}}</text><template v-if='!detailPageButtonsPositionReadOnly'><uni-data-checkbox :disabled='detailPageButtonsPositionReadOnly' v-model='entity.detailPageButtonsPosition' :localdata='detailPageButtonsPositionRange' /></template>
</uni-forms-item>

        </uni-forms>
      </view>
      
    </view>
    
    <view v-if="originalChildrenReady" class='yzp-detail-children yzp-child-inline-actions'><ChildList1676947774218887170 :key="id + ':1676947774218887170'" :parent_id='id' :parentReadOnlyCondition='readOnlyCondition' :parent_page_sn='page_sn' :is_son_page='true' :child_page_open_type='1' ref='ChildList1676947774218887170' /><ChildList1678023451326115842 :key="id + ':1678023451326115842'" :parent_id='id' :parentReadOnlyCondition='readOnlyCondition' :parent_page_sn='page_sn' :is_son_page='true' :child_page_open_type='1' ref='ChildList1678023451326115842' /></view><view v-else class='section-view'>为避免数据丢失，请先保存当前页面的数据，再维护子表。</view>
    <view class='yzp-detail-fixed-spacer' style="height:150px;" v-if="!is_props"></view><view class='yzp-detail-fixed-actions'><view class='bottom-buttons' :class="{ 'is-embedded': is_props }"><button type='warn' size="mini" v-if="!readOnlyCondition && page_is_delete && $yzp.hasPagePermission(page_sn,'is_delete')" @click='deleteEntity()'>删除</button><button type='primary' size="mini" v-if="!readOnlyCondition && !page_is_function_table && (id ? page_is_save : page_is_new) && $yzp.hasPagePermission(page_sn,id ? 'is_update' : 'is_new')" @click='saveEntity()'>保存</button><button type='default' size="mini" v-if="$deviceInfo.is_pc || is_props" @click="closeDetail()">关闭</button><button size='mini' type='default' v-if='customerButtonShow1675705392114606082' @click='customerButtonHandler1675705392114606082'>生成代码</button>
<button size='mini' type='default' v-if='customerButtonShow1676949833760571394' @click='customerButtonHandler1676949833760571394'>列权限</button>
<button size='mini' type='default' v-if='customerButtonShow1677942658826280962' @click='customerButtonHandler1677942658826280962'>列排序</button>
<button size='mini' type='default' v-if='customerButtonShow1678020383436009473' @click='customerButtonHandler1678020383436009473'>配置表</button>
<button size='mini' type='default' v-if='customerButtonShow1761377189732839425' @click='customerButtonHandler1761377189732839425'>复制页面</button>
<button size='mini' type='default' v-if='customerButtonShow1696339787104047106' @click='customerButtonHandler1696339787104047106'>创建菜单</button>
<button size='mini' type='default' v-if='customerButtonShow2111122691124760576' @click='customerButtonHandler2111122691124760576'>详情布局</button>
<button size='mini' type='default' v-if='customerButtonShow1880945414320971778' @click='customerButtonHandler1880945414320971778'>生成客户端代码</button>
</view></view>
  </view>
</template>
<script>
import utils from "@/common/utils";
import yzp from "@/common/yzp_runtime/yzp-runtime";
import project from "@/common/project";
import { createOriginalRemoteOptionsMixin } from '@/common/yzp_runtime/originalRemoteOptionsMixin';
import ChildList1676947774218887170 from "@/pages/yzp/config_page_column-list-6218036784398336.vue";
import ChildList1678023451326115842 from "@/pages/yzp/config_button-list-7097193256583168.vue";

const originalRecordId=value=>typeof value==='string' && !['null','undefined'].includes(value.trim())?value.trim():'';

export default {
  mixins:[createOriginalRemoteOptionsMixin([{"id":"2200000000000000105","field":"yzAdminTypeId","list":"yz_admin_type_list","endpoint":"/admin/auto/config_page/6191175925956608/findNameIdYzAdminType2200000000000000105","requireParent":false,"requireTargetParent":false,"sameParent":false,"targetParentField":null,"readonlyField":"yzAdminTypeIdReadOnly"},{"id":"1671100304320462849","field":"configTableId","list":"config_table_list","endpoint":"/admin/auto/config_page/6191175925956608/findNameIdConfigTable1671100304320462849","requireParent":false,"requireTargetParent":false,"sameParent":false,"targetParentField":null,"readonlyField":"configTableIdReadOnly"}])],
  components: {
    ChildList1676947774218887170,ChildList1678023451326115842,
  },
  props: ['is_props', 'props_id', 'props_parent_id', 'props_parent_page_sn', 'parentReadOnlyCondition'],
  data() {
    return {
      id: '',
      parent_id: '',
      yzpMenuId: '',
      page_sn: '6191175925956608',
      parent_page_sn: '',
      formParametersName: 'formParameters6191175925956608',
      loadEntitySuccess: false,
      detailLoadState: 'loading',
      detailLoadError: '',
      detailLoadOptions: null,
      yz_admin_type_list:[],config_table_list:[],childPlaceRange:[{"text":"\u4E00\u62D6N","value":"OneWithMany"},{"text":"\u6807\u7B7E\u663E\u793A","value":"Tab"},{"text":"\u65B0\u9875\u9762\u6253\u5F00","value":"NewPage"}],typeRange:[{"text":"\u9ED8\u8BA4","value":0},{"text":"\u9009\u62E9\u9875","value":1},{"text":"\u591A\u9009\u9875","value":2}],mobileListPageStyleTypeRange:[{"text":"\u4F20\u7EDF\u6837\u5F0F","value":1},{"text":"Grid\u6837\u5F0F","value":2},{"text":"Grid\u5E26\u5934\u50CF","value":3}],detailPageButtonsPositionRange:[{"text":"\u56FA\u5B9A\u5E95\u90E8","value":0},{"text":"\u5B50\u8868\u4E0A\u9762","value":1}],originalButtons:[{"id":"1675705392114606082","name":"\u751F\u6210\u4EE3\u7801","action":1,"save":"NotSave","confirm":false,"confirmMsg":"","target":"/admin/custom/config_page/generate_all","close":false},{"id":"1676949833760571394","name":"\u5217\u6743\u9650","action":1,"save":"NotSave","confirm":false,"confirmMsg":"","target":"/admin/custom/config_page/config_page_columns","close":false},{"id":"1677942658826280962","name":"\u5217\u6392\u5E8F","action":1,"save":"NotSave","confirm":false,"confirmMsg":"","target":"/admin/custom/config_page/config_columns_sort","close":false},{"id":"1678020383436009473","name":"\u914D\u7F6E\u8868","action":1,"save":"NotSave","confirm":false,"confirmMsg":"","target":"/admin/custom/config_page/to_config_table","close":false},{"id":"1761377189732839425","name":"\u590D\u5236\u9875\u9762","action":1,"save":"NotSave","confirm":false,"confirmMsg":"","target":"/admin/custom/config_page/copy_page","close":false},{"id":"1696339787104047106","name":"\u521B\u5EFA\u83DC\u5355","action":1,"save":"NotSave","confirm":false,"confirmMsg":"","target":"/admin/custom/config_page/create_menu","close":false},{"id":"2111122691124760576","name":"\u8BE6\u60C5\u5E03\u5C40","action":1,"save":"NotSave","confirm":false,"confirmMsg":"","target":"/admin/custom/config_page/detail_layout","close":false},{"id":"1880945414320971778","name":"\u751F\u6210\u5BA2\u6237\u7AEF\u4EE3\u7801","action":1,"save":"NotSave","confirm":false,"confirmMsg":"","target":"/admin/custom/config_page/generate_app_all","close":false}],page_is_update:true,page_is_save:true,page_is_delete:true,page_is_new:true,page_is_copy:false,page_is_function_table:false,detailGridColumns:2,permissionVersion:0,permissionsReady:false,recordReady:false,saving:false,routeReadOnly:false,changes:{},
      
      
      entity: {
        id:"",yzAdminTypeId:"",name:"",configTableTableName:"",orderBy:"",whereSql:"",configTableId:"",exactDataManageMatchField:"",pageSize:"",isEdit:"",isNew:"",isUpdate:"",isDelete:"",isSearch:"",isSum:"",isBatchDelete:"",isImport:"",isExport:"",isMultiSelect:"",isExportEdit:"",exportMethod:"",isCopy:"",readOnlyCondition:"",importMethod:"",buttonVisible:"",isAfterAdd:"",isAfterSave:"",isBeforeSave:"",childPlace:"",isAfterDelete:"",isRepeatPwd:"",saveAutoClose:"",childStyle:"",isBeforeDelete:"",configTableName:"",isAutoHide:"",isListEdit:"",parentConfigTableId:"",parentConfigTableName:"",type:"",isBeforeQuery:0,parentConfigPageId:"",isBeforeGet:"",parentConfigPageName:"",isNotGenerateDetailPage:"",yzProjectName:"",importNo:"",mobileListPageStyleType:"",isAutoBackOnMobileSave:0,cols:2,isUpdateEditColumnsOnly:"",detailPageButtonsPosition:"",
      },
      entity_column_readonly: {
        id:true,yzAdminTypeId:false,name:false,configTableTableName:false,orderBy:false,whereSql:false,configTableId:false,exactDataManageMatchField:false,pageSize:false,isEdit:false,isNew:false,isUpdate:false,isDelete:false,isSearch:false,isSum:false,isBatchDelete:false,isImport:false,isExport:false,isMultiSelect:false,isExportEdit:false,exportMethod:false,isCopy:false,readOnlyCondition:false,importMethod:false,buttonVisible:false,isAfterAdd:false,isAfterSave:false,isBeforeSave:false,childPlace:false,isAfterDelete:false,isRepeatPwd:false,saveAutoClose:false,childStyle:false,isBeforeDelete:false,configTableName:false,isAutoHide:false,isListEdit:false,parentConfigTableId:false,parentConfigTableName:false,type:false,isBeforeQuery:false,parentConfigPageId:false,isBeforeGet:false,parentConfigPageName:false,isNotGenerateDetailPage:false,yzProjectName:true,importNo:false,mobileListPageStyleType:false,isAutoBackOnMobileSave:false,cols:false,isUpdateEditColumnsOnly:false,detailPageButtonsPosition:false,
      },
      entity_rules: {
        id:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},yzAdminTypeId:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},name:{rules:[{"required":true,"errorMessage":"\u540D\u79F0\u4E3A\u5FC5\u586B\u9879"},{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},configTableTableName:{rules:[{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},orderBy:{rules:[{"maxLength":500,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},whereSql:{rules:[]},configTableId:{rules:[{"required":true,"errorMessage":"\u914D\u7F6E\u8868\u4E3A\u5FC5\u586B\u9879"},{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},exactDataManageMatchField:{rules:[{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},pageSize:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isEdit:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isNew:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isUpdate:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isDelete:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isSearch:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isSum:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isBatchDelete:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isImport:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isExport:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isMultiSelect:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isExportEdit:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},exportMethod:{rules:[{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},isCopy:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},readOnlyCondition:{rules:[{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},importMethod:{rules:[{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},buttonVisible:{rules:[{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},isAfterAdd:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isAfterSave:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isBeforeSave:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},childPlace:{rules:[{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},isAfterDelete:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isRepeatPwd:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},saveAutoClose:{rules:[{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},childStyle:{rules:[{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},isBeforeDelete:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},configTableName:{rules:[{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},isAutoHide:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isListEdit:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},parentConfigTableId:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},parentConfigTableName:{rules:[{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},type:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isBeforeQuery:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},parentConfigPageId:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isBeforeGet:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},parentConfigPageName:{rules:[{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},isNotGenerateDetailPage:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},yzProjectName:{rules:[{"maxLength":50,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},importNo:{rules:[{"maxLength":45,"errorMessage":"\u957F\u5EA6\u9700\u5728{maxLength}\u4E2A\u5B57\u7B26\u4EE5\u5185"}]},mobileListPageStyleType:{rules:[{"required":true,"errorMessage":"\u79FB\u52A8\u7AEF\u5217\u8868\u9875\u6837\u5F0F\u4E3A\u5FC5\u586B\u9879"},{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isAutoBackOnMobileSave:{rules:[{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},cols:{rules:[{"required":true,"errorMessage":"PC\u8BE6\u60C5\u9875\u6BCF\u884C\u5217\u6570\u4E3A\u5FC5\u586B\u9879"},{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},isUpdateEditColumnsOnly:{rules:[{"required":true,"errorMessage":"\u4EC5\u66F4\u65B0\u7F16\u8F91\u9875\u5B57\u6BB5\u4E3A\u5FC5\u586B\u9879"},{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},detailPageButtonsPosition:{rules:[{"required":true,"errorMessage":"\u8BE6\u60C5\u9875\u6309\u94AE\u4F4D\u7F6E\u4E3A\u5FC5\u586B\u9879"},{"pattern":"^-?\\d\u002B$","errorMessage":"\u53EA\u80FD\u8F93\u5165\u6574\u6570"}]},
      }
    }
  },
  watch: {
    readOnlyCondition(readOnly) {
      if (this.page_is_function_table) return;
      if (readOnly) this.invalidateOriginalOptions();
      else this.scheduleOriginalOptions(true);
    },
    props_id() { if (this.is_props) this.initPage({ id: this.props_id, parent_id: this.props_parent_id, parent_page_sn: this.props_parent_page_sn }); },
    props_parent_id() { if (this.is_props) this.initPage({ id: this.props_id, parent_id: this.props_parent_id, parent_page_sn: this.props_parent_page_sn }); },
    
  },
  computed: {
    idReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.id; },
yzAdminTypeIdReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.yzAdminTypeId; },
nameReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.name; },
configTableTableNameReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.configTableTableName; },
orderByReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.orderBy; },
whereSqlReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.whereSql; },
configTableIdReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.configTableId; },
exactDataManageMatchFieldReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.exactDataManageMatchField; },
pageSizeReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.pageSize; },
isEditReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isEdit; },
isNewReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isNew; },
isUpdateReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isUpdate; },
isDeleteReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isDelete; },
isSearchReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isSearch; },
isSumReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isSum; },
isBatchDeleteReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isBatchDelete; },
isImportReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isImport; },
isExportReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isExport; },
isMultiSelectReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isMultiSelect; },
isExportEditReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isExportEdit; },
exportMethodReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.exportMethod; },
isCopyReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isCopy; },
readOnlyConditionReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.readOnlyCondition; },
importMethodReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.importMethod; },
buttonVisibleReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.buttonVisible; },
isAfterAddReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isAfterAdd; },
isAfterSaveReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isAfterSave; },
isBeforeSaveReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isBeforeSave; },
childPlaceReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.childPlace; },
isAfterDeleteReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isAfterDelete; },
isRepeatPwdReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isRepeatPwd; },
saveAutoCloseReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.saveAutoClose; },
childStyleReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.childStyle; },
isBeforeDeleteReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isBeforeDelete; },
configTableNameReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.configTableName; },
isAutoHideReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isAutoHide; },
isListEditReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isListEdit; },
parentConfigTableIdReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.parentConfigTableId; },
parentConfigTableNameReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.parentConfigTableName; },
typeReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.type; },
isBeforeQueryReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isBeforeQuery; },
parentConfigPageIdReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.parentConfigPageId; },
isBeforeGetReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isBeforeGet; },
parentConfigPageNameReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.parentConfigPageName; },
isNotGenerateDetailPageReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isNotGenerateDetailPage; },
yzProjectNameReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.yzProjectName; },
importNoReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.importNo; },
mobileListPageStyleTypeReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.mobileListPageStyleType; },
isAutoBackOnMobileSaveReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isAutoBackOnMobileSave; },
colsReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.cols; },
isUpdateEditColumnsOnlyReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.isUpdateEditColumnsOnly; },
detailPageButtonsPositionReadOnly() { return this.readOnlyCondition || this.entity_column_readonly.detailPageButtonsPosition; },
customerButtonShow1675705392114606082() { this.permissionVersion;return this.detailLoadState==='ready' && yzp.isButtonVisible({"buttonId":"1675705392114606082","visibleScheme":"Normal","visibleRuleJson":""},this.entity,this.readOnlyCondition); },
customerButtonShow1676949833760571394() { this.permissionVersion;return this.detailLoadState==='ready' && yzp.isButtonVisible({"buttonId":"1676949833760571394","visibleScheme":"Normal","visibleRuleJson":""},this.entity,this.readOnlyCondition); },
customerButtonShow1677942658826280962() { this.permissionVersion;return this.detailLoadState==='ready' && yzp.isButtonVisible({"buttonId":"1677942658826280962","visibleScheme":"Normal","visibleRuleJson":""},this.entity,this.readOnlyCondition); },
customerButtonShow1678020383436009473() { this.permissionVersion;return this.detailLoadState==='ready' && yzp.isButtonVisible({"buttonId":"1678020383436009473","visibleScheme":"Normal","visibleRuleJson":""},this.entity,this.readOnlyCondition); },
customerButtonShow1761377189732839425() { this.permissionVersion;return this.detailLoadState==='ready' && yzp.isButtonVisible({"buttonId":"1761377189732839425","visibleScheme":"Normal","visibleRuleJson":""},this.entity,this.readOnlyCondition); },
customerButtonShow1696339787104047106() { this.permissionVersion;return this.detailLoadState==='ready' && yzp.isButtonVisible({"buttonId":"1696339787104047106","visibleScheme":"Normal","visibleRuleJson":""},this.entity,this.readOnlyCondition); },
customerButtonShow2111122691124760576() { this.permissionVersion;return this.detailLoadState==='ready' && yzp.isButtonVisible({"buttonId":"2111122691124760576","visibleScheme":"Normal","visibleRuleJson":""},this.entity,this.readOnlyCondition); },
customerButtonShow1880945414320971778() { this.permissionVersion;return this.detailLoadState==='ready' && yzp.isButtonVisible({"buttonId":"1880945414320971778","visibleScheme":"Normal","visibleRuleJson":""},this.entity,this.readOnlyCondition); },
hasVisibleCustomerButtons() { this.permissionVersion;return this.originalButtons.some(button=>this['customerButtonShow'+button.id]); },
parentId() { return this.parent_id || ''; },
originalChildrenReady() { return this.recordReady && this.permissionsReady && Boolean(this.id) && originalRecordId(this.entity.id)===this.id; },
readOnlyCondition() { this.permissionVersion;return !this.permissionsReady || Boolean(this.id && !this.recordReady) || Boolean(this.parentReadOnlyCondition || this.routeReadOnly || getApp().globalData.readOnly || (this.page_is_function_table ? !this.page_is_update : this.id ? !this.page_is_update : !this.page_is_new)) || !yzp.hasPagePermission(this.page_sn,this.page_is_function_table || this.id ? 'is_update' : 'is_new'); },

    
  },
  created() {
    // 独立范围观察不覆盖原AutoPostBack/AutoSave字段watcher，也不改变控件布局。
    
  },
  onUnload() { this.disposeOriginalDetail(); },
  beforeUnmount() { this.disposeOriginalDetail(); },
  mounted: function () {
    if (this.is_props) {
      var e = {};
      e.id = this.props_id;
      e.parent_id = this.props_parent_id;
      e.parent_page_sn = this.props_parent_page_sn;
      this.initPage(e);
    }
  },
  onLoad: function (e) {
    this.initPage(e);
  },
  methods: {
    // 成功写入只失效关联资源的角标，普通详情读取不产生刷新事件。
    notifyMenuMutation() {
      uni.$emit('yzpMenuChanged', { pageId: '6191175925956608', tableName: 'config_page' });
    },
    initPage(e = {}) {
      this.beginOriginalDetail(e);
      this.detailLoadOptions = {...e};
      var that = this;
      // 功能表没有物理业务表，不能把菜单或 URL 参数当作实体 ID 使用。
      this.id = this.page_is_function_table ? '' : originalRecordId(e.id);
      this.parent_id = originalRecordId(e.parent_id || e.parentId);
      this.parent_page_sn = originalRecordId(e.parent_page_sn || e.parentPageId);
      // 入口标识仅用于导航定位，不参与后端权限判定。
      this.yzpMenuId = e.yzpMenuId || '';

      //全局只读
      if (getApp().globalData.readOnly) {
        this.page_is_update = false
      }

      //初始化成对象，不然会当字符串处理，会报错
      var formParameters = uni.getStorageSync(this.formParametersName) || {};
      formParameters.configPage = {};
      uni.setStorageSync(this.formParametersName, formParameters);

      // 权限和记录共享当前详情上下文，重试只在当前记录重新发起读取。
      let settled = false;
      const current = this.originalContext();
      const fail = res => {
        if (settled || !current()) return;
        settled = true;
        that.failDetailLoad(res, '无法读取详情权限');
      };
      const task = this.refreshCurrentPermissions(() => {
        if (settled || !current()) return;
        settled = true;
        that.permissionsReady = true;
        that.initPageAfterPermissions();
      }, fail, {showLoading: false, showError: false, timeout: 25000, complete: fail});
      if (!task) fail();
    },
    initPageAfterPermissions: function () {
      if (!this.page_is_function_table && !utils.isBlank(this.id)) {
        this.getEntity();
        return;
      }
      this.detailLoadState = 'ready';
      // 功能表无物理详情，仅启用原控件与当前表单候选。
      if (this.page_is_function_table) this.markOriginalRecordReady();
      this.scheduleOriginalOptions(true);
    },
    retryDetailLoad() {
      if (this.detailLoadState === 'error' && this.detailLoadOptions) this.initPage(this.detailLoadOptions);
    },
    failDetailLoad(res, fallback) {
      const message = /timeout/i.test(res?.errMsg || '') ? '读取超时，请重试' : (res?.msg || res?.message || fallback);
      if (this.detailLoadState === 'ready') {
        // 已加载记录刷新失败时保留最近一次成功的表单。
        uni.showModal({showCancel: false, content: message});
      } else {
        this.detailLoadError = message;
        this.detailLoadState = 'error';
      }
    },
    buildParentIdQuery: function () {
      // 单条接口需要父级范围时才追加 parentId，普通页面和历史 undefined 字符串都不传。
      if (utils.isBlank(this.parent_id) || this.parent_id === 'undefined' || this.parent_id === 'null') {
        return '';
      }
      return '?parentId=' + this.parent_id;
    },
    readonlyDisplayText: function (value, joiner) {
      // 只读态统一展示文本，兼容数组、JSON 数组字符串和普通字符串。
      var separator = joiner || '、';
      if (value === null || value === undefined) {
        return '';
      }
      var normalizedValue = value;
      if (typeof normalizedValue === 'string') {
        var text = normalizedValue.trim();
        if (!text) {
          return '';
        }
        if (text.indexOf('[') === 0 && text.lastIndexOf(']') === text.length - 1) {
          try {
            normalizedValue = JSON.parse(text);
          } catch (e) {
            return normalizedValue;
          }
        } else {
          return normalizedValue;
        }
      }
      if (Array.isArray(normalizedValue)) {
        return normalizedValue.map(function (item) {
          if (item === null || item === undefined) {
            return '';
          }
          if (typeof item === 'object') {
            return item.text || item.name || item.realName || item.value || item.id || '';
          }
          return String(item);
        }).filter(function (item) {
          return item !== '';
        }).join(separator);
      }
      if (typeof normalizedValue === 'object') {
        return normalizedValue.text || normalizedValue.name || normalizedValue.realName || normalizedValue.value || normalizedValue.id || '';
      }
      return String(normalizedValue);
    },
    /** 页面/弹层进入使用同一实例边界，旧回调不能写到下一条记录。 */
beginOriginalDetail(options) {
 this.disposeOriginalDetail();this._alive=true;this._detailTasks=[];this._detailRead=0;this.entity={id:"",yzAdminTypeId:"",name:"",configTableTableName:"",orderBy:"",whereSql:"",configTableId:"",exactDataManageMatchField:"",pageSize:"",isEdit:"",isNew:"",isUpdate:"",isDelete:"",isSearch:"",isSum:"",isBatchDelete:"",isImport:"",isExport:"",isMultiSelect:"",isExportEdit:"",exportMethod:"",isCopy:"",readOnlyCondition:"",importMethod:"",buttonVisible:"",isAfterAdd:"",isAfterSave:"",isBeforeSave:"",childPlace:"",isAfterDelete:"",isRepeatPwd:"",saveAutoClose:"",childStyle:"",isBeforeDelete:"",configTableName:"",isAutoHide:"",isListEdit:"",parentConfigTableId:"",parentConfigTableName:"",type:"",isBeforeQuery:0,parentConfigPageId:"",isBeforeGet:"",parentConfigPageName:"",isNotGenerateDetailPage:"",yzProjectName:"",importNo:"",mobileListPageStyleType:"",isAutoBackOnMobileSave:0,cols:2,isUpdateEditColumnsOnly:"",detailPageButtonsPosition:"",};this.changes={};this.loadEntitySuccess=false;this.detailLoadState='loading';this.detailLoadError='';this.recordReady=false;this.permissionsReady=false;this.saving=false;this._applyingServerForm=false;this.routeReadOnly=options.parentReadOnly==='1';this.initializeMultiSelections?.();
},
/** 卸载只取消本详情的任务与订阅，不触发保存或父表刷新。 */
disposeOriginalDetail() {this._alive=false;this.invalidateOriginalOptions();this._detailEpoch=(this._detailEpoch||0)+1;(this._detailTasks||[]).forEach(task=>task?.abort?.());this._detailTasks=[];this.disposeMultiSelections?.();},
/** 当前身份用于迟到隔离，不能替代后端真实授权。 */
currentIdentity() {return JSON.stringify([uni.getStorageSync('loginStateId')||'',uni.getStorageSync('sysParams')||{}]);},
/** 新建保存只允许过渡到服务端确认的ID，父级和身份仍沿用原详情。 */
originalContext(recordId=this.id) {const epoch=this._detailEpoch,parent=this.parent_id,identity=this.currentIdentity();return ()=>Boolean(this._alive&&epoch===this._detailEpoch&&recordId===this.id&&parent===this.parent_id&&identity===this.currentIdentity());},
/** 不裁剪、不补null；原整entity由固定页C#归一器兼容处理。 */
originalRequest(options) {
 const current=this.originalContext(),epoch=this._detailEpoch,parent=this.parent_id,identity=this.currentIdentity(),method=String(options.method||'GET').toUpperCase(),route=String(options.url||'').split('?')[0];
 const copying=method==='POST'&&route.startsWith("/admin/auto/config_page/6191175925956608"+'/copy/');
 const mutation=copying||route==="/admin/auto/config_page/6191175925956608"&&method==='DELETE'||method==='POST'&&["/admin/auto/config_page/6191175925956608"+'/add',"/admin/auto/config_page/6191175925956608"+'/update'].includes(route);
 if(mutation){
  this.permissionVersion++;
  // 复制使用独立权限，并且只能复制当前详情已加载的记录。
  if(this.saving||(copying ? route!=="/admin/auto/config_page/6191175925956608"+'/copy/'+this.id||!this.canCopyOriginalRecord : this.readOnlyCondition))return null;
  this.saving=true;
 }
 const read=route.startsWith("/admin/auto/config_page/6191175925956608"+'/detail/'),sequence=read?++this._detailRead:0,active=()=>current()&&(!read||sequence===this._detailRead)&&(typeof options.isCurrent!=='function'||options.isCurrent());
 const complete=options.complete,success=options.success,fail=options.fail;
 const task=yzp.request({...options,isCurrent:active,success:res=>{if(active())success?.call(options,res);},fail:error=>{if(active())fail?.call(options,error);},complete:value=>{if(this._alive&&epoch===this._detailEpoch&&parent===this.parent_id&&identity===this.currentIdentity()){if(mutation)this.saving=false;complete?.call(options,value);}}});
 if(task)this._detailTasks.push(task);else if(mutation)this.saving=false;return task;
},
/** 详情读取和保存回显可能改字段，Vue 本轮 watcher 只更新显示与候选，不触发自动保存。 */
applyOriginalServerForm(entity) {
 const token=Symbol();
 this._applyingServerForm=token;
 this.entity=entity;
 this.$nextTick(()=>{if(this._applyingServerForm===token)this._applyingServerForm=false;});
},
/** 保留原300ms候选/控件准备时序，只有实际VO标识一致才开放子表。 */
markOriginalRecordReady() {this.recordReady=Boolean(this.id&&originalRecordId(this.entity.id)===this.id);const current=this.originalContext();setTimeout(()=>{if(current())this.loadEntitySuccess=true;},300);},
/** 已验证多选桥接使用原实体；changes仅用于内部选择状态，不替换整entity请求。 */
change(field,value) {if(this.readOnlyCondition||!["yzAdminTypeId","name","orderBy","whereSql","configTableId","exactDataManageMatchField","pageSize","isEdit","isNew","isUpdate","isDelete","isSearch","isSum","isBatchDelete","isImport","isExport","isMultiSelect","isExportEdit","exportMethod","isCopy","readOnlyCondition","importMethod","buttonVisible","isAfterAdd","isAfterSave","isBeforeSave","childPlace","isAfterDelete","isRepeatPwd","saveAutoClose","childStyle","isBeforeDelete","configTableName","isAutoHide","isListEdit","parentConfigTableId","parentConfigTableName","type","isBeforeQuery","parentConfigPageId","isBeforeGet","parentConfigPageName","isNotGenerateDetailPage","importNo","mobileListPageStyleType","isAutoBackOnMobileSave","cols","isUpdateEditColumnsOnly","detailPageButtonsPosition"].includes(field))return;this.entity[field]=value;this.changes[field]=value;},
/** 当前详情区分权限读取成功和失败，离开或重试会取消旧轮次。 */
refreshCurrentPermissions(done, fail = done, options = {}) {
 const current = this.originalContext();
 const finish = callback => value => {
  if (current()) { this.permissionVersion++; callback?.(value); }
 };
 const task = yzp.refreshCurrentPermissions(finish(done), finish(fail), {...options, isCurrent: current});
 if (task) this._detailTasks.push(task);
 return task;
},
copyEntity() { this.confirmOriginalRecordAction('copy'); },
deleteEntity() { this.confirmOriginalRecordAction('delete'); },
/** 删除和复制的确认、权限复核及回执都归属打开弹窗时的详情。 */
confirmOriginalRecordAction(operation) {
 const current=this.originalContext(),id=this.id,deleting=operation==='delete';
 const available=()=>{
  this.permissionVersion++;
  return current()&&Boolean(id)&&originalRecordId(this.entity?.id)===id&&
   this.recordReady&&this.permissionsReady&&!this.saving&&
   (deleting ? !this.readOnlyCondition&&this.page_is_delete&&yzp.hasPagePermission(this.page_sn,'is_delete') : this.canCopyOriginalRecord);
 };
 if(!available())return;
 const confirmation=Symbol();
 this._originalRecordConfirmation=confirmation;
 uni.showModal({
  title:deleting?'确定要删除吗？':'确定要复制吗？',
  ...(deleting?{confirmColor:'#0ab3ad'}:{}),
  success:modal=>{
   if(this._originalRecordConfirmation!==confirmation)return;
   this._originalRecordConfirmation=null;
   if(!modal.confirm||!available())return;
   this._detailRead++;
   this.originalRequest({
    url:"/admin/auto/config_page/6191175925956608"+(deleting?'':'/copy/'+id)+this.buildParentIdQuery(),
    method:deleting?'DELETE':'POST',
    ...(deleting?{data:{...this.entity,id}}:{}),
    sendSessionId:true,
    success:res=>{
     if(res.code!=200){uni.showModal({showCancel:false,content:res.msg});return;}
     this.notifyMenuMutation();
     if(!current())return;
     this.emitDetailChange(operation);
     if(current())this.closeDetail();
    }
   });
  }
 });
},
/** 按原Save/NotSave、确认、固定接口或页面动作执行，不接受调用方改写动作。 */
runOriginalButton(id) {
 const button=this.originalButtons.find(item=>item.id===id);if(!button||!this['customerButtonShow'+id])return;const current=this.originalContext(),that=this;
 const available=active=>{if(!active())return false;that.permissionVersion++;return that['customerButtonShow'+id];};
 const action=active=>{
  if(button.action===1)that.originalRequest({url:'/admin/sys/config_button/execute',method:'POST',data:{buttonId:id,entityId:that.id,entity:that.entity},sendSessionId:true,isCurrent:active,success(res){if(res.code===200)that.notifyMenuMutation();yzp.customButtonHandler(res,that,button.close,'detail',active);}});
  else if(button.action===2){const handler=project['customerButtonHandler'+id];if(typeof handler!=='function')throw new Error('项目未提供原按钮扩展：'+id);uni.navigateTo({url:'/'+button.target,success(){if(active())handler(that.entity);}});}
  else if(button.action===3){if(typeof window==='undefined')throw new Error('原新窗口按钮只支持Web端。');window.open(location.href.split('pages')[0]+button.target+'?id='+that.id,'_blank');}
 };
 const execute=()=>{
  if(!available(current))return;
  if(button.save==='NotSave')action(current);
  else that.saveEntity((_,savedCurrent)=>{if(available(savedCurrent))action(savedCurrent);});
 };
 if(button.confirm)uni.showModal({content:button.confirmMsg||'您确定'+button.name+'吗？',success(modal){if(modal.confirm)execute();}});else execute();
},

    loadOriginalOptions2200000000000000105() {this.loadOriginalRemoteOptions("2200000000000000105");},
yzAdminTypeIdDetailChange(item) { if(this.yzAdminTypeIdReadOnly) return; this.entity.yzAdminTypeId=item ? item.id : ''; this.entity.yzAdminTypeName=item ? item.name : ''; },
loadOriginalOptions1671100304320462849() {this.loadOriginalRemoteOptions("1671100304320462849");},
configTableIdDetailChange(item) { if(this.configTableIdReadOnly) return; this.entity.configTableId=item ? item.id : ''; this.entity.configTableName=item ? item.name : ''; },
customerButtonHandler1675705392114606082() { this.runOriginalButton("1675705392114606082"); },
customerButtonHandler1676949833760571394() { this.runOriginalButton("1676949833760571394"); },
customerButtonHandler1677942658826280962() { this.runOriginalButton("1677942658826280962"); },
customerButtonHandler1678020383436009473() { this.runOriginalButton("1678020383436009473"); },
customerButtonHandler1761377189732839425() { this.runOriginalButton("1761377189732839425"); },
customerButtonHandler1696339787104047106() { this.runOriginalButton("1696339787104047106"); },
customerButtonHandler2111122691124760576() { this.runOriginalButton("2111122691124760576"); },
customerButtonHandler1880945414320971778() { this.runOriginalButton("1880945414320971778"); },
showCustomerButtons() { const current=this.originalContext(),actions=this.originalButtons.filter(button=>this['customerButtonShow'+button.id]);if(!actions.length){uni.showToast({title:'暂无可用操作',icon:'none'});return;}uni.showActionSheet({itemList:actions.map(button=>button.name),success:res=>{if(current()&&actions[res.tapIndex])this['customerButtonHandler'+actions[res.tapIndex].id]();}}); },

    
    
    
    /** 留在只读显示中的已选文本仍来自原详情，编辑候选仅在当前表单就绪时加载。 */
    canLoadOriginalOptions() {
      return this._alive && this.permissionsReady && this.detailLoadState === 'ready'
        && (this.page_is_function_table || !this.readOnlyCondition);
    },
    invalidateOriginalOptions() {
      this._originalOptionsEpoch = (this._originalOptionsEpoch || 0) + 1;
      this._originalOptionWork = null;
    },
    /** 合并同一轮详情回填和联动观察器，恢复编辑时同时补载固定及动态候选。 */
    scheduleOriginalOptions(includeFixed = false) {
      if (!this.canLoadOriginalOptions()) return;
      if (this.page_is_function_table) {
        if (includeFixed) this.initLists();
        else this.initDynamicLists();
        return;
      }
      if (this._originalOptionWork) {
        this._originalOptionWork.includeFixed ||= includeFixed;
        return;
      }
      const work = { includeFixed };
      const current = this.originalContext();
      this._originalOptionWork = work;
      this.$nextTick(() => {
        if (this._originalOptionWork !== work) return;
        this._originalOptionWork = null;
        if (!current() || !this.canLoadOriginalOptions()) return;
        if (work.includeFixed) this.initLists();
        this.initDynamicLists();
      });
    },
    /** 详情回填时可能尚未触发字段观察器，候选直接消费当前表单的已配置联动值。 */
    originalOptionParameters() {
      const stored = uni.getStorageSync(this.formParametersName) || {};
      const fields = [];
      const values = {...stored.configPage};
      for (const field of fields) values[field] = this.entity[field];
      return {...stored, configPage: values};
    },
    /** 只读切换或重新读取当前记录后，旧候选回执不再写入原组件。 */
    requestOriginalOptions(options) {
      if (!this.canLoadOriginalOptions()) return null;
      const epoch = this._originalOptionsEpoch;
      const previous = options.isCurrent;
      const isCurrent = () => this.canLoadOriginalOptions() && epoch === this._originalOptionsEpoch && (!previous || previous());
      return this.originalRequest({...options, isCurrent});
    },
    initLists: function () {
      if (!this.canLoadOriginalOptions()) return;
      var that = this;
      that.loadOriginalOptions2200000000000000105();
that.loadOriginalOptions1671100304320462849();

    },
    refreshSonsData: function () {
      // this.getEntity();
      if (!this.originalChildrenReady) return;
      this.$refs.ChildList1676947774218887170?.refreshData();
this.$refs.ChildList1678023451326115842?.refreshData();
    },
    initDynamicLists: function () {
      if (!this.canLoadOriginalOptions()) return;
      var that = this;
      
    },
    emitDetailChange(action, entity, method) {
      // 仅修改保存时携带最新实体；新增、删除等动作继续使用旧字符串事件。
      var payload = action;
      if (action == 'save' && method == 'update' && entity && entity.id) {
        payload = {
          action: action,
          method: method,
          entity: entity
        };
      }
      if (this.is_props) {
        this.$emit('onChange', payload);
        return;
      }
      const openerEventChannel = this.getOpenerEventChannel ? this.getOpenerEventChannel() : null;
      if (openerEventChannel && openerEventChannel.emit) {
        openerEventChannel.emit('onChange', payload);
      }
    },
    closeDetail() {
      if (this.is_props) {
        this.$emit('onPopClose');
        return;
      }
      // 独立路由页关闭时复用全局返回兜底，避免没有历史栈时停留空操作。
      yzp.back();
    },
    getEntity: function () {
      if (this.page_is_function_table) {
        // 功能表没有物理业务表，刷新时只重载候选数据，避免访问标准详情接口。
        this.markOriginalRecordReady();
        this.scheduleOriginalOptions(true);
        return;
      }
      const that = this;
      const context = this.originalContext(), read = this._detailRead + 1;
      const current = () => context() && read === that._detailRead;
      let settled = false;
      // 业务失败、请求超时和无有效正文完成时统一收口，旧轮次不改变当前表单。
      const fail = res => {
        if (settled || !current()) return;
        settled = true;
        that.failDetailLoad(res, '无法读取详情数据');
      };
      const task = this.originalRequest({
        url: '/admin/auto/config_page/6191175925956608/detail/' + that.id + that.buildParentIdQuery(),
        sendSessionId: true,
        showLoading: false,
        showError: false,
        timeout: 25000,
        success(res) {
          if (settled || !current()) return;
          if (res.code != 200) { fail(res); return; }
          // 既有记录必须由当前请求回读同一字符串 ID，再进入原表单及写入口。
          if (!res.data || Array.isArray(res.data) || originalRecordId(res.data.id) !== that.id) {
            fail({msg: '详情返回记录与当前页面不一致，请刷新后重试'});
            return;
          }
          settled = true;
          that.invalidateOriginalOptions();
          that.applyOriginalServerForm(res.data);
          that.markOriginalRecordReady();
          that.detailLoadState = 'ready';
          that.scheduleOriginalOptions(true);
        },
        fail,
        complete: fail
      });
      if (!task) fail();
    },
    // 校验阶段只保留第一次保存。切换记录或会话时，新表单可以独立开始校验。
    async validateOriginalSave(onValid) {
      const current = this.originalContext();
      if (this._originalSaveValidation?.()) return;
      this._originalSaveValidation = current;
      const available = () => this._originalSaveValidation === current && current() &&
        !this.readOnlyCondition && !this.saving && (this.page_is_function_table || (this.id ? this.page_is_save : this.page_is_new));
      try {
        while (available()) {
          await this.$nextTick();
          const form = this.$refs.entityForm;
          if (!available() || !form) return;
          const values = JSON.stringify(this.entity);
          let failure;
          try { await form.validate(); } catch (error) { failure = { error }; }
          if (!available() || this.$refs.entityForm !== form) return;
          // 校验期间编辑了表单时，重新校验当前值再调用原保存或业务按钮。
          if (values !== JSON.stringify(this.entity)) continue;
          if (failure) {
            const err = failure.error;
            console.log('表单错误信息：', err);
            return;
          }
          return onValid(current);
        }
      } finally {
        if (this._originalSaveValidation === current) this._originalSaveValidation = null;
      }
    },
    saveEntity: async function (successFunction, close) {
      this.permissionVersion++;
      if (!this._alive || this.saving || this.readOnlyCondition || (!this.page_is_function_table && (this.id ? !this.page_is_save : !this.page_is_new))) return;
      var that = this;
      return this.validateOriginalSave(validationCurrent => {
        // 功能表沿用先校验再执行按钮的入口，没有标准 add/update。
        if (this.page_is_function_table) {
          successFunction?.({ code: 200, data: that.entity }, validationCurrent);
          return;
        }
        var method = 'add';
        if (!utils.isBlank(this.id)) {
          method = 'update';
        }
        
        const submitted = JSON.parse(JSON.stringify(that.entity));
        let resumeSave;
        that.originalRequest({
          url: '/admin/auto/config_page/6191175925956608/' + method + that.buildParentIdQuery(),
          data: that.entity,
          sendSessionId: true,
          method: 'POST',
          complete() {
            if (resumeSave) that.$nextTick(() => { if (resumeSave()) that.saveEntity(successFunction, close); });
          },
          success: function (res) {
            if (res.code == 200) {
              const savedId = originalRecordId(res.data?.id);
              if (!savedId || method === 'update' && savedId !== that.id) {
                that.recordReady = false;
                uni.showModal({ showCancel: false, content: '保存返回记录与当前页面不一致，请重新读取后确认' });
                return;
              }
              const savedCurrent = that.originalContext(savedId);
              that.notifyMenuMutation();
              if (!validationCurrent()) return;
              that.id = savedId;
              // 只比较实际请求发出以后的可写字段。回执已经包含同一编辑时直接接受回显。
              const pending = Object.fromEntries(["yzAdminTypeId","name","orderBy","whereSql","configTableId","exactDataManageMatchField","pageSize","isEdit","isNew","isUpdate","isDelete","isSearch","isSum","isBatchDelete","isImport","isExport","isMultiSelect","isExportEdit","exportMethod","isCopy","readOnlyCondition","importMethod","buttonVisible","isAfterAdd","isAfterSave","isBeforeSave","childPlace","isAfterDelete","isRepeatPwd","saveAutoClose","childStyle","isBeforeDelete","configTableName","isAutoHide","isListEdit","parentConfigTableId","parentConfigTableName","type","isBeforeQuery","parentConfigPageId","isBeforeGet","parentConfigPageName","isNotGenerateDetailPage","importNo","mobileListPageStyleType","isAutoBackOnMobileSave","cols","isUpdateEditColumnsOnly","detailPageButtonsPosition"].filter(field => {
                const actual = JSON.stringify(that.entity[field]);
                return actual !== JSON.stringify(submitted[field]) && actual !== JSON.stringify(res.data[field]);
              }).map(field => [field, that.entity[field]]));
              that.applyOriginalServerForm(res.data);
              that.markOriginalRecordReady();
              if (!that.readOnlyCondition && Object.keys(pending).length > 0) {
                // 保留服务器回显和新输入。返还操作结果，但在新输入保存前保持详情打开。
                that.entity = {...that.entity, ...pending};
                if (successFunction || close)
                  resumeSave = that.originalContext();
                that.emitDetailChange('save', res.data, method);
                return;
              }
              // 新建后先确认真实记录ID，再继续原“先保存再执行”按钮动作。
              if (successFunction) {
                successFunction(res, savedCurrent);
              }
              if (!savedCurrent()) return;
              that.emitDetailChange('save', res.data, method);
              if (!savedCurrent()) return;
              if (that.is_props) {
                that.closeDetail();
              } else if (close || (!that.$deviceInfo.is_pc && false)) {
                that.closeDetail();
              } else {
                that.refreshSonsData();
              }
            } else {
              uni.showModal({
                showCancel: false,
                content: res.msg
              })
            }
          },
        })
      });
    }
  }
}
</script>
<style></style>
