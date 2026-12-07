import yzp from './yzp-runtime';

const scopeEvents = ['onChangeProject', 'onLoginLoadTop', 'onLogout'];

/** 平台和生成项目共用原回填页的表选择、确认和回执。 */
export default {
  data() {
    return { tablesLoaded: false, backfillUnavailable: false, configTableId: '', tableList: [], selectedTable: null, result: null, backfilling: false };
  },
  computed: {
    resultDetails() { return this.result?.details || []; }
  },
  created() {
    this._maintenanceScopeChanged = () => {
      yzp.resetOriginalDetailRequests(this);
      this._maintenanceLoad = this._maintenanceConfirmation = this._maintenanceBackfill = null;
      this.configTableId = '';
      this.tableList = [];
      this.tablesLoaded = false;
      this.backfillUnavailable = false;
      this.backfilling = false;
      this.handleTableChange(null);
      if (uni.getStorageSync('loginStateId') && this.activeTab !== 'menus') this.loadTables();
    };
    for (const event of scopeEvents) uni.$on(event, this._maintenanceScopeChanged);
  },
  onUnload() { this.disposeMaintenancePage(); },
  beforeUnmount() { this.disposeMaintenancePage(); },
  methods: {
    /** 旧页面、表选项和回填的迟到通知不能作用于新视图。 */
    disposeMaintenancePage() {
      if (!this._maintenanceScopeChanged) return;
      for (const event of scopeEvents) uni.$off(event, this._maintenanceScopeChanged);
      this._maintenanceScopeChanged = null;
      yzp.resetOriginalDetailRequests(this);
    },
    loadTables() {
      if (!this._maintenanceScopeChanged) return;
      const context = yzp.captureOriginalDetailContext(this);
      const load = this._maintenanceLoad = Symbol();
      const current = () => context() && this._maintenanceLoad === load;
      return yzp.request({
        url: '/admin/sys/system_maintenance/tables', sendSessionId: true, method: 'POST', isCurrent: current,
        success: res => {
          if (!current()) return;
          if (res.code == 200) {
            this.tableList = res.data || [];
            this.tablesLoaded = true;
            this.backfillUnavailable = false;
          } else if (res.code === 403 || res.code === 500 && res.msg === '无权执行此操作。') {
            // 原维护页用单独的拒绝提示，空候选和已有结果不能留在新权限上下文里。
            this.backfillUnavailable = true;
            this.tablesLoaded = false;
            this.tableList = [];
            this.configTableId = '';
            this.handleTableChange(null);
          } else yzp.showErrorModal(res.msg);
        }
      });
    },
    handleTableChange(item) {
      this._maintenanceSelection = Symbol();
      this._maintenanceConfirmation = null;
      this.selectedTable = item || null;
      this.result = null;
    },
    /** 一次确认只发起一次原回填请求，并绑定弹窗打开时的表、项目和会话。 */
    confirmBackfill() {
      if (!this._maintenanceScopeChanged || this.backfillUnavailable || this._maintenanceConfirmation || this.backfilling) return;
      const configTableId = this.configTableId;
      if (!configTableId) {
        uni.showToast({ title: '请选择配置表', icon: 'none' });
        return;
      }
      const context = yzp.captureOriginalDetailContext(this);
      const selection = this._maintenanceSelection;
      const current = () => context() && this._maintenanceSelection === selection &&
        this.configTableId === configTableId && this.activeTab !== 'menus';
      const confirmation = this._maintenanceConfirmation = Symbol();
      const finish = () => {
        if (this._maintenanceConfirmation === confirmation) this._maintenanceConfirmation = null;
      };
      uni.showModal({
        title: '确认回填', content: '将重算并覆盖当前表已有联接字段值',
        success: result => {
          if (this._maintenanceConfirmation !== confirmation) return;
          finish();
          if (result.confirm && current()) this.backfillJoinColumns(configTableId, current);
        },
        complete: finish
      });
    },
    backfillJoinColumns(configTableId, current) {
      const action = this._maintenanceBackfill = Symbol();
      const applies = () => this._maintenanceBackfill === action && current();
      this.backfilling = true;
      return yzp.request({
        url: '/admin/sys/system_maintenance/backfill_join_columns', sendSessionId: true, method: 'POST',
        data: { configTableId }, isCurrent: applies,
        success: res => {
          if (!applies()) return;
          if (res.code != 200) return yzp.showErrorModal(res.msg);
          if (res.data?.configTableId !== configTableId) return yzp.showErrorModal('回填结果与配置表不一致。');
          this.result = res.data;
          yzp.showSuccessToast();
        },
        complete: () => {
          // 完成通知可来自旧视图；只结束仍登记的同一次提交。
          if (this._maintenanceBackfill !== action) return;
          this._maintenanceBackfill = null;
          this.backfilling = false;
        }
      });
    }
  }
};
