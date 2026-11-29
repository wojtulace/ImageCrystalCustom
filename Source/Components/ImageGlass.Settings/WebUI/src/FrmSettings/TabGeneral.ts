// ImageCrystal modifications by xenon, 2026-10-18; see NOTICE.ImageCrystal.txt.
import { getChangedSettingsFromTab } from '@/helpers';

export default class TabGeneral {

  /**
   * Loads settings for tab General.
   */
  static loadSettings() {
    query('#Lnk_StartupDir').title = _pageSettings.startUpDir || '(unknown)';
    query('#Lnk_ConfigDir').title = _pageSettings.configDir || '(unknown)';
    query('#Lnk_UserConfigFile').title = _pageSettings.userConfigFilePath || '(unknown)';
    query<HTMLInputElement>('#PhotoSessionFolder').placeholder = _pageSettings.defaultPhotoSessionFolder;


    // ImageInfoTags is a string array
    const imgTags = _pageSettings.config.ImageInfoTags as number[] || [];
    query<HTMLTextAreaElement>('[name="ImageInfoTags"]').value = imgTags.join('; ');

    // load available image info tags
    query('#LblAvailableTags').innerHTML = _pageSettings.enums.ImageInfoUpdateTypes.map(tag => `<i class="text-code">${tag}</i>`).join('; ');
  }


  /**
   * Adds events for tab General.
   */
  static addEvents() {
    query('#Lnk_StartupDir').addEventListener('click', () => post('Lnk_StartupDir', _pageSettings.startUpDir), false);
    query('#Lnk_ConfigDir').addEventListener('click', () => post('Lnk_ConfigDir', _pageSettings.configDir), false);
    query('#Lnk_UserConfigFile').addEventListener('click', () => post('Lnk_UserConfigFile', _pageSettings.userConfigFilePath), false);

    const sessionFolder = query<HTMLInputElement>('#PhotoSessionFolder');
    query('#BtnBrowsePhotoSessionFolder').addEventListener('click', async () => {
      const path = await postAsync<string | null>('BrowsePhotoSessionFolder', sessionFolder.value);
      if (path) sessionFolder.value = path;
    }, false);
    query('#BtnResetPhotoSessionFolder').addEventListener('click', () => { sessionFolder.value = ''; }, false);

    query('[name="ImageInfoTags"]').addEventListener('blur', TabGeneral.onImageInfoTagsBlur, false);
    query('#LnkResetImageInfoTags').addEventListener('click', TabGeneral.resetImageInfoTags, false);
  }


  /**
   * Save settings as JSON object.
   */
  static exportSettings() {
    const settings = getChangedSettingsFromTab('general');

    // ImageInfoTags
    settings.ImageInfoTags = TabGeneral.getImageInfoTags();

    if (query<HTMLTextAreaElement>('[name="ImageInfoTags"]').checkValidity()) {
      const originalTagsString = _pageSettings.config.ImageInfoTags?.toString();
      const newTagsString = settings.ImageInfoTags?.toString();

      if (newTagsString === originalTagsString) {
        delete settings.ImageInfoTags;
      }
    }
    else {
      delete settings.ImageInfoTags;
    }

    return settings;
  }


  // reset image info tags to default
  private static resetImageInfoTags() {
    const el = query<HTMLTextAreaElement>('[name="ImageInfoTags"]');
    const defaultTags = _pageSettings.defaultImageInfoTags as string[] || [];

    el.value = defaultTags.join('; ');
  }


  // Handle when the ImageInfoTags box is blur.
  private static onImageInfoTagsBlur() {
    const el = query<HTMLTextAreaElement>('[name="ImageInfoTags"]');
    if (!el.checkValidity()) return;

    el.value = TabGeneral.getImageInfoTags().join('; ');
  }

  // gets image info tags
  private static getImageInfoTags() {
    const el = query<HTMLTextAreaElement>('[name="ImageInfoTags"]');
    const tags = el.value.split(';').map(i => i.trim()).filter(Boolean);

    return tags;
  }
}
