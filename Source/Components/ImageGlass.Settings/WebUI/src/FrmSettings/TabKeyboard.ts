import { IMenuHotkeyItem } from '@/@types/FrmSettings';
import { getChangedSettingsFromTab, renderHotkeyListEl } from '@/helpers';
import Language from '../common/Language';

export default class TabKeyboard {
  private static _items: IMenuHotkeyItem[] = [];
  private static _overrides: Record<string, string[]> = {};
  private static _hasChanges = false;

  private static arraysEqual(a: string[], b: string[]) {
    if (a.length !== b.length) return false;
    return a.every((v, i) => v === b[i]);
  }

  /**
   * Loads settings for tab Keyboard.
   */
  static loadSettings() {
    TabKeyboard._items = (_pageSettings.menuHotkeyItems || []).map(item => ({
      ...item,
      hotkeys: [...(item.hotkeys || [])],
      defaultHotkeys: [...(item.defaultHotkeys || [])],
    }));

    TabKeyboard._overrides = {};
    const existing = (_pageSettings.config?.MenuHotkeys || {}) as Record<string, string[]>;
    for (const key of Object.keys(existing)) {
      TabKeyboard._overrides[key] = [...(existing[key] || [])];
    }
    TabKeyboard._hasChanges = false;

    TabKeyboard.renderTable();
  }

  /**
   * Adds events for tab Keyboard.
   */
  static addEvents() {
    query<HTMLInputElement>('#Txt_SearchMenuHotkeys')?.addEventListener('input', () => {
      TabKeyboard.applyFilter();
    }, false);
  }

  private static renderTable() {
    const tbody = query('#Table_MenuHotkeys > tbody');
    if (!tbody) return;
    tbody.innerHTML = '';

    for (const item of TabKeyboard._items) {
      const tr = document.createElement('tr');
      tr.dataset.id = item.id;
      tr.dataset.search = `${item.label} ${item.id}`.toLowerCase();

      const tdName = document.createElement('td');
      tdName.className = 'col-valign--center text-nowrap';
      tdName.textContent = item.label;

      const tdHotkeys = document.createElement('td');
      tdHotkeys.className = 'col-valign--center';
      const ul = document.createElement('ul');
      ul.className = 'ig-list-horizontal';
      tdHotkeys.appendChild(ul);

      const tdActions = document.createElement('td');
      tdActions.className = 'col-valign--center text-nowrap';
      const btnReset = document.createElement('button');
      btnReset.type = 'button';
      btnReset.setAttribute('lang-text', '_._Reset');
      btnReset.textContent = '[Reset]';
      btnReset.addEventListener('click', () => {
        item.hotkeys = [...item.defaultHotkeys];
        delete TabKeyboard._overrides[item.id];
        TabKeyboard._hasChanges = true;
        TabKeyboard.bindRowHotkeys(ul, item);
      }, false);
      tdActions.appendChild(btnReset);

      tr.appendChild(tdName);
      tr.appendChild(tdHotkeys);
      tr.appendChild(tdActions);
      tbody.appendChild(tr);

      Language.loadForEl(tdActions);
      TabKeyboard.bindRowHotkeys(ul, item);
    }

    TabKeyboard.applyFilter();
  }

  private static bindRowHotkeys(ul: HTMLUListElement, item: IMenuHotkeyItem) {
    renderHotkeyListEl(ul, item.hotkeys, () => {
      const updated = queryAll('.hotkey-item > kbd', ul).map(el => el.innerText.trim()).filter(Boolean);
      item.hotkeys = updated;
      if (TabKeyboard.arraysEqual(updated, item.defaultHotkeys)) {
        delete TabKeyboard._overrides[item.id];
      }
      else {
        TabKeyboard._overrides[item.id] = updated;
      }
      TabKeyboard._hasChanges = true;
    });
  }

  private static applyFilter() {
    const term = (query<HTMLInputElement>('#Txt_SearchMenuHotkeys')?.value || '').trim().toLowerCase();
    queryAll<HTMLTableRowElement>('#Table_MenuHotkeys > tbody > tr').forEach(tr => {
      const text = tr.dataset.search || '';
      tr.hidden = term.length > 0 && !text.includes(term);
    });
  }

  /**
   * Save settings as JSON object.
   */
  static exportSettings() {
    const settings = getChangedSettingsFromTab('keyboard');
    if (TabKeyboard._hasChanges) {
      settings.MenuHotkeys = { ...TabKeyboard._overrides };
    }
    return settings;
  }
}
