using TCFModManager.App.Localization;
using TCFModManager.App.Services;
using TCFModManager.App.ViewModels;
using TCFModManager.App.Views;
using TCFModManager.Core.Services;
using TCFModManager.Core.SpModApi;
using Wpf.Ui.Controls;

namespace TCFModManager.App.Help;

//
// What the Help page holds and in what order: sections, the how-tos in each, and the steps of each
// how-to. The words are in Strings.resx; this file is only the shape.
//
// Every string is a Func rather than a string, read each time it is shown, so the page follows a
// language change the way the rest of the app does.
//
// A step is a format string, and its {0}, {1}... are filled from the label of the control the step
// names - the same key that control reads. That keeps a step's button name identical to the button
// on screen in every language, and after any rename, without a translator having to find it.
//
internal static class HelpCatalog
{
    public static IReadOnlyList<HelpSection> Sections { get; } =
    [
        new(StartSectionId, () => Strings.Help_Start_Title, SymbolRegular.Rocket24, null,
        [
            Topic("start.setup", () => Strings.Help_Start_Setup_Title,
                Step(() => Strings.Help_Start_Setup_Step1, () => Strings.Nav_Options),
                Step(() => Strings.Help_Start_Setup_Step2,
                    () => Strings.Options_InstallFolderHeader, () => Strings.Options_Browse),
                Step(() => Strings.Help_Start_Setup_Step3, () => Strings.Common_Save))
                .WithNote(() => Strings.Help_Start_Setup_Note)
                .WithKeywords(() => Strings.Help_Start_Setup_Keywords)
                .WithPage(typeof(OptionsPage)),

            Topic("start.version", () => Strings.Help_Start_Version_Title,
                Step(() => Strings.Help_Start_Version_Step1),
                Step(() => Strings.Help_Start_Version_Step2,
                    () => Strings.Nav_Options, () => Strings.Options_InstallFolderHeader),
                Step(() => Strings.Help_Start_Version_Step3, () => Strings.Common_Save))
                .WithKeywords(() => Strings.Help_Start_Version_Keywords)
                .WithPage(typeof(OptionsPage)),

            // OPEN-87 Part C.
            Topic("start.opening", () => Strings.Help_Start_Opening_Title,
                Step(() => Strings.Help_Start_Opening_Step1),
                Step(() => Strings.Help_Start_Opening_Step2,
                    () => Strings.Startup_InBackground, () => Strings.Nav_ServerMap, () => Strings.Nav_AppUpdate))
                .WithNote(() => Strings.Help_Start_Opening_Note)
                .WithKeywords(() => Strings.Help_Start_Opening_Keywords),

            // OPEN-52 N20/N21.
            Topic("start.keys", () => Strings.Help_Start_Keys_Title,
                Step(() => Strings.Help_Start_Keys_Step1),
                Step(() => Strings.Help_Start_Keys_Step2, () => Strings.Common_Rescan),
                Step(() => Strings.Help_Start_Keys_Step3, () => Strings.Nav_Browse, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Start_Keys_Step4, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Start_Keys_Step5, () => Strings.Nav_Back, () => Strings.Nav_Forward),
                Step(() => Strings.Help_Start_Keys_Step6, () => Strings.Nav_Browse, () => Strings.Nav_Installed))
                .WithKeywords(() => Strings.Help_Start_Keys_Keywords),

            // OPEN-56 N18.
            Topic("start.backforward", () => Strings.Help_Start_BackForward_Title,
                Step(() => Strings.Help_Start_BackForward_Step1, () => Strings.Nav_Back, () => Strings.Nav_Forward),
                Step(() => Strings.Help_Start_BackForward_Step2),
                Step(() => Strings.Help_Start_BackForward_Step3))
                .WithKeywords(() => Strings.Help_Start_BackForward_Keywords),

            // OPEN-61.
            Topic("start.copy", () => Strings.Help_Start_Copy_Title,
                Step(() => Strings.Help_Start_Copy_Step1),
                Step(() => Strings.Help_Start_Copy_Step2),
                Step(() => Strings.Help_Start_Copy_Step3, () => Strings.Nav_Diagnose, () => Strings.Nav_Profile, () => Strings.Nav_Downloads),
                Step(() => Strings.Help_Start_Copy_Step4, () => Strings.Copy_Name, () => Strings.Copy_Version, () => Strings.Copy_List))
                .WithKeywords(() => Strings.Help_Start_Copy_Keywords),
        ]),

        new("profile", () => Strings.Nav_Profile, SymbolRegular.Person24, typeof(ProfilePage),
        [
            Topic("profile.stats", () => Strings.Help_Profile_Stats_Title,
                Step(() => Strings.Help_Profile_Stats_Step1, () => Strings.Nav_Profile, () => Strings.Profile_StatsHeader),
                Step(() => Strings.Help_Profile_Stats_Step2,
                    () => Strings.Profile_TabOverall, () => Strings.Profile_TabPmc, () => Strings.Profile_TabScav),
                Step(() => Strings.Help_Profile_Stats_Step3))
                .WithNote(() => Strings.Help_Profile_Stats_Note)
                .WithKeywords(() => Strings.Help_Profile_Stats_Keywords),

            Topic("profile.check", () => Strings.Help_Play_Check_Title,
                Step(() => Strings.Help_Play_Check_Step1, () => Strings.Nav_Profile),
                Step(() => Strings.Help_Play_Check_Step2, () => Strings.Play_CheckAgain),
                Step(() => Strings.Help_Play_Check_Step3,
                    () => Strings.Common_ReviewAndInstall, () => Strings.ModLists_Apply))
                .WithNote(() => Strings.Help_Play_Check_Note)
                .WithKeywords(() => Strings.Help_Play_Check_Keywords),

            // OPEN-52 N28.
            Topic("profile.needs", () => Strings.Help_Profile_Needs_Title,
                Step(() => Strings.Help_Profile_Needs_Step1, () => Strings.Nav_Profile),
                Step(() => Strings.Help_Profile_Needs_Step2, () => Strings.Nav_Dependencies))
                .WithKeywords(() => Strings.Help_Profile_Needs_Keywords),

            Topic("profile.quickplay", () => Strings.Help_QuickPlay_Title,
                Step(() => Strings.Help_QuickPlay_Step1, () => Strings.QuickPlay_Title),
                Step(() => Strings.Help_QuickPlay_Step2),
                Step(() => Strings.Help_QuickPlay_Step3,
                    () => Strings.Nav_Options, () => Strings.Options_StartingSptHeader, () => Strings.Options_QuickShortcutButton))
                .WithNote(() => Strings.Help_QuickPlay_Note)
                .WithKeywords(() => Strings.Help_QuickPlay_Keywords),
        ]),

        new("server", () => Strings.Nav_Server, SymbolRegular.Server24, typeof(ServerPage),
        [
            Topic("server.start", () => Strings.Help_Play_Start_Title,
                Step(() => Strings.Help_Play_Start_Step1, () => Strings.Nav_Server),
                Step(() => Strings.Help_Play_Start_Step2,
                    () => Strings.Play_ServerHeader, () => Strings.Play_StartServer),
                Step(() => Strings.Help_Play_Start_Step3, () => Strings.Nav_Profile, () => Strings.Play_OpenLauncher))
                .WithNote(() => Strings.Help_Play_Start_Note)
                .WithKeywords(() => Strings.Help_Play_Start_Keywords),

            Topic("server.stopwithgame", () => Strings.Help_StopWithGame_Title,
                Step(() => Strings.Help_StopWithGame_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_StartingSptHeader, () => Strings.Options_StopServerWithGameTitle),
                Step(() => Strings.Help_StopWithGame_Step2, () => Strings.Play_KeepServerRunning))
                .WithNote(() => Strings.Help_StopWithGame_Note, () => Strings.Options_StopServerIgnoresHeadlessTitle)
                .WithKeywords(() => Strings.Help_StopWithGame_Keywords),

            // OPEN-52 N33.
            Topic("server.headless", () => Strings.Help_Server_Headless_Title,
                Step(() => Strings.Help_Server_Headless_Step1, () => Strings.Nav_Server, () => Strings.Play_StartHeadlessWithServer),
                Step(() => Strings.Help_Server_Headless_Step2, () => Strings.Play_StartServer, () => Strings.Play_Restart))
                .WithKeywords(() => Strings.Help_Server_Headless_Keywords),
        ]),

        new("browse", () => Strings.Nav_Browse, SymbolRegular.Apps24, typeof(BrowsePage),
        [
            Topic("browse.compatible", () => Strings.Help_Browse_Compatible_Title,
                Step(() => Strings.Help_Browse_Compatible_Step1, () => Strings.Nav_Browse),
                Step(() => Strings.Help_Browse_Compatible_Step2),
                Step(() => Strings.Help_Browse_Compatible_Step3,
                    () => Strings.Filter_More, () => Strings.Filter_SectionSptVersion, () => Strings.Common_ClearFilters))
                .WithKeywords(() => Strings.Help_Browse_Compatible_Keywords),

            Topic("browse.filters", () => Strings.Help_Browse_Filters_Title,
                Step(() => Strings.Help_Browse_Filters_Step1,
                    () => Strings.Nav_Browse, () => Strings.Nav_Installed, () => Strings.Filter_More),
                Step(() => Strings.Help_Browse_Filters_Step2),
                Step(() => Strings.Help_Browse_Filters_Step3, () => Strings.Common_ClearFilters),
                Step(() => Strings.Help_Browse_Filters_Step4))
                .WithNote(() => Strings.Help_Browse_Filters_Note,
                    () => Strings.Common_SaveAsDefault, () => Strings.Common_RestoreDefaults, () => Strings.Common_ClearFilters)
                .WithKeywords(() => Strings.Help_Browse_Filters_Keywords),

            Topic("browse.dates", () => Strings.Help_Browse_Dates_Title,
                Step(() => Strings.Help_Browse_Dates_Step1,
                    () => Strings.Nav_Browse, () => Strings.Filter_More,
                    () => Strings.Filter_SectionPublished, () => Strings.Filter_SectionUpdated),
                Step(() => Strings.Help_Browse_Dates_Step2,
                    () => Strings.Filter_DateLast30Days, () => Strings.Filter_DateCustom),
                Step(() => Strings.Help_Browse_Dates_Step3,
                    () => Strings.Filter_SectionSearchIn, () => Strings.Filter_SearchTitleOnly))
                .WithKeywords(() => Strings.Help_Browse_Dates_Keywords),

            // OPEN-25: named filter presets, on Browse and Installed.
            Topic("browse.presets", () => Strings.Help_Browse_Presets_Title,
                Step(() => Strings.Help_Browse_Presets_Step1,
                    () => Strings.Filter_More, () => Strings.Filter_SectionPresets, () => Strings.Filter_PresetSave),
                Step(() => Strings.Help_Browse_Presets_Step2),
                Step(() => Strings.Help_Browse_Presets_Step3))
                .WithNote(() => Strings.Help_Browse_Presets_Note, () => Strings.Common_SaveAsDefault)
                .WithKeywords(() => Strings.Help_Browse_Presets_Keywords),

            Topic("browse.install",
                ByMode(() => Strings.Help_Browse_Install_Title, () => Strings.Help_Browse_Install_Title_Monitor),
                Step(() => Strings.Help_Browse_Install_Step1, () => Strings.Nav_Browse),
                Step(() => Strings.Help_Browse_Install_Step2,
                    () => Strings.ReadModPage_ButtonOpen, () => Strings.Common_Continue),
                Step(() => Strings.Help_Browse_Install_Step3, () => Strings.Common_Continue),
                Step(ByMode(() => Strings.Help_Browse_Install_Step4, () => Strings.Help_Browse_Install_Step4_Monitor),
                    () => Strings.Nav_Downloads))
                .WithNote(ByMode(() => Strings.Help_Browse_Install_Note, () => Strings.Help_Browse_Install_Note_Monitor))
                .WithKeywords(() => Strings.Help_Browse_Install_Keywords),

            Topic("browse.author", () => Strings.Help_Browse_Author_Title,
                Step(() => Strings.Help_Browse_Author_Step1, () => Strings.Nav_Browse),
                Step(() => Strings.Help_Browse_Author_Step2))
                .WithKeywords(() => Strings.Help_Browse_Author_Keywords),

            Topic("browse.follow", () => Strings.Help_Browse_Follow_Title,
                Step(() => Strings.Help_Browse_Follow_Step1),
                Step(() => Strings.Help_Browse_Follow_Step2, () => Strings.Author_Follow, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Browse_Follow_Step3,
                    () => Strings.Nav_Browse, () => Strings.Filter_More, () => Strings.Filter_ByFollowedAuthors))
                .WithNote(() => Strings.Help_Browse_Follow_Note, () => Strings.Nav_Options, () => Strings.Followed_Header)
                .WithKeywords(() => Strings.Help_Browse_Follow_Keywords),

            // OPEN-87 Part D.
            Topic("browse.followmods", () => Strings.Help_Browse_FollowMods_Title,
                Step(() => Strings.Help_Browse_FollowMods_Step1,
                    () => Strings.Nav_Browse, () => Strings.Nav_Installed, () => Strings.Follow_Menu),
                Step(() => Strings.Help_Browse_FollowMods_Step2, () => Strings.Filter_FollowedMods, () => Strings.Nav_Browse),
                Step(() => Strings.Help_Browse_FollowMods_Step3, () => Strings.Filter_More, () => Strings.Filter_FollowedMods))
                .WithNote(() => Strings.Help_Browse_FollowMods_Note, () => Strings.Nav_Options, () => Strings.FollowedMods_Header)
                .WithKeywords(() => Strings.Help_Browse_FollowMods_Keywords),

            Topic("browse.ignore", () => Strings.Help_Browse_Ignore_Title,
                Step(() => Strings.Help_Browse_Ignore_Step1, () => Strings.Nav_Browse, () => Strings.Browse_MenuIgnore),
                Step(() => Strings.Help_Browse_Ignore_Step2,
                    () => Strings.Filter_More, () => Strings.Filter_IgnoredOnly, () => Strings.Browse_MenuStopIgnoring))
                .WithNote(() => Strings.Help_Browse_Ignore_Note, () => Strings.Nav_Options, () => Strings.Ignored_Header)
                .WithKeywords(() => Strings.Help_Browse_Ignore_Keywords),

            Topic("browse.details", () => Strings.Help_Browse_Details_Title,
                Step(() => Strings.Help_Browse_Details_Step1, () => Strings.Nav_Browse, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Browse_Details_Step2))
                .WithNote(() => Strings.Help_Browse_Details_Note)
                .WithKeywords(() => Strings.Help_Browse_Details_Keywords),

            Topic("browse.spmodactions", () => Strings.Help_Browse_SpModActions_Title,
                Step(() => Strings.Help_Browse_SpModActions_Step1),
                Step(() => Strings.Help_Browse_SpModActions_Step2, () => Strings.Nav_Browse, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Browse_SpModActions_Step3))
                .WithNote(() => Strings.Help_Browse_SpModActions_Note)
                .WithKeywords(() => Strings.Help_Browse_SpModActions_Keywords)
                .WithPage(typeof(BrowsePage)),

            Topic("browse.hideinstalled", () => Strings.Help_Browse_HideInstalled_Title,
                Step(() => Strings.Help_Browse_HideInstalled_Step1,
                    () => Strings.Nav_Browse, () => Strings.Filter_More, () => Strings.Filter_HideInstalled,
                    () => Strings.Filter_ShowHeader),
                Step(() => Strings.Help_Browse_HideInstalled_Step2, () => Strings.Common_SaveAsDefault))
                .WithNote(() => Strings.Help_Browse_HideInstalled_Note)
                .WithKeywords(() => Strings.Help_Browse_HideInstalled_Keywords),

            Topic("browse.addon", () => Strings.Help_Browse_Addon_Title,
                Step(() => Strings.Help_Browse_Addon_Step1, () => Strings.Nav_Browse),
                Step(() => Strings.Help_Browse_Addon_Step2),
                Step(() => Strings.Help_Browse_Addon_Step3))
                .WithNote(() => Strings.Help_Browse_Addon_Note)
                .WithKeywords(() => Strings.Help_Browse_Addon_Keywords),

            Topic("browse.addonanyway", () => Strings.Help_Browse_AddonAnyway_Title,
                Step(() => Strings.Help_Browse_AddonAnyway_Step1),
                Step(() => Strings.Help_Browse_AddonAnyway_Step2, () => Strings.Addon_ActionInstallAnyway))
                .WithNote(() => Strings.Help_Browse_AddonAnyway_Note)
                .WithKeywords(() => Strings.Help_Browse_AddonAnyway_Keywords),

            Topic("browse.addonsearch", () => Strings.Help_Browse_AddonSearch_Title,
                Step(() => Strings.Help_Browse_AddonSearch_Step1, () => Strings.Nav_Browse),
                Step(() => Strings.Help_Browse_AddonSearch_Step2))
                .WithNote(() => Strings.Help_Browse_AddonSearch_Note, () => Strings.Filter_ListingsModsOnly, () => Strings.Browse_AddonMatchesToggle)
                .WithKeywords(() => Strings.Help_Browse_AddonSearch_Keywords),

            // OPEN-89: addons as their own cards, on Browse and Installed.
            Topic("browse.listings", () => Strings.Help_Browse_Listings_Title,
                Step(() => Strings.Help_Browse_Listings_Step1,
                    () => Strings.Nav_Browse, () => Strings.Nav_Installed, () => Strings.Filter_More, () => Strings.Filter_ShowHeader),
                Step(() => Strings.Help_Browse_Listings_Step2,
                    () => Strings.Filter_ListingsModsAndAddons, () => Strings.Filter_ListingsModsOnly, () => Strings.Filter_ListingsAddonsOnly),
                Step(() => Strings.Help_Browse_Listings_Step3, () => Strings.Nav_Browse))
                .WithNote(() => Strings.Help_Browse_Listings_Note, () => Strings.Nav_Browse)
                .WithKeywords(() => Strings.Help_Browse_Listings_Keywords),
        ]),

        new("installed", () => Strings.Nav_Installed, SymbolRegular.CheckmarkCircle24, typeof(InstalledPage),
        [
            Topic("installed.updates", () => Strings.Help_Installed_Updates_Title,
                Step(() => Strings.Help_Installed_Updates_Step1, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Installed_Updates_Step2,
                    () => Strings.Filter_UpdateAny, () => Strings.Filter_UpdateNeeded))
                .WithKeywords(() => Strings.Help_Installed_Updates_Keywords),

            Topic("installed.update", () => Strings.Help_Installed_Update_Title,
                Step(() => Strings.Help_Installed_Update_Step1,
                    () => Strings.Nav_Installed, () => Strings.Installed_DetailsAndVersions),
                Step(ByMode(() => Strings.Help_Installed_Update_Step2, () => Strings.Help_Installed_Update_Step2_Monitor),
                    () => Strings.ModUpdate_Update, () => Strings.ModUpdate_Redownload),
                Step(() => Strings.Help_Installed_Update_Step3, () => Strings.Common_Continue))
                .WithNote(() => Strings.Help_Installed_Update_Note,
                    () => Strings.Installed_MultiSelect, () => Strings.Installed_UpdateSelected)
                .WithKeywords(() => Strings.Help_Installed_Update_Keywords),

            // OPEN-52 N1.
            Topic("installed.skip", () => Strings.Help_Installed_Skip_Title,
                Step(() => Strings.Help_Installed_Skip_Step1, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Installed_Skip_Step2, () => Strings.Installed_StopSkipping, () => Strings.Installed_DetailsAndVersions))
                .WithKeywords(() => Strings.Help_Installed_Skip_Keywords),

            // OPEN-58.
            Topic("installed.heldback", () => Strings.Help_Installed_HeldBack_Title,
                Step(() => Strings.Help_Installed_HeldBack_Step1, () => Strings.Nav_Installed, () => Strings.Filter_UpdateHeldBack),
                Step(() => Strings.Help_Installed_HeldBack_Step2))
                .WithKeywords(() => Strings.Help_Installed_HeldBack_Keywords),

            // OPEN-53 N2.
            Topic("installed.goback", () => Strings.Help_Installed_GoBack_Title,
                Step(() => Strings.Help_Installed_GoBack_Step1, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Installed_GoBack_Step2, () => Strings.Installed_GoBack))
                .WithNote(() => Strings.Help_Installed_GoBack_Note, () => Strings.Nav_Options, () => Strings.Options_RemovedModsHeader)
                .WithKeywords(() => Strings.Help_Installed_GoBack_Keywords),

            Topic("installed.views", () => Strings.Help_Installed_Views_Title,
                Step(() => Strings.Help_Installed_Views_Step1,
                    () => Strings.Nav_Installed, () => Strings.Installed_ViewCards,
                    () => Strings.Installed_ViewGroups, () => Strings.Installed_ViewList),
                Step(() => Strings.Help_Installed_Views_Step2))
                .WithKeywords(() => Strings.Help_Installed_Views_Keywords),

            // OPEN-66.
            Topic("installed.cardlayouts", () => Strings.Help_Installed_CardLayouts_Title,
                Step(() => Strings.Help_Installed_CardLayouts_Step1,
                    () => Strings.Nav_Installed, () => Strings.Nav_Browse, () => Strings.Filter_More, () => Strings.CardLayout_SectionHeader),
                Step(() => Strings.Help_Installed_CardLayouts_Step2, () => Strings.CardLayout_Edit, () => Strings.CardLayout_New),
                Step(() => Strings.Help_Installed_CardLayouts_Step3,
                    () => Strings.CardLayout_SizeHeader, () => Strings.CardLayout_WidthHeader, () => Strings.CardLayout_PictureHeader),
                Step(() => Strings.Help_Installed_CardLayouts_Step4, () => Strings.CardLayout_Use, () => Strings.CardLayout_MakeDefault),
                Step(() => Strings.Help_Installed_CardLayouts_Step5,
                    () => Strings.Nav_Installed, () => Strings.CardLayout_ButtonPlacementHeader,
                    () => Strings.CardLayout_ButtonsBottom, () => Strings.CardLayout_ButtonsSide))
                .WithNote(() => Strings.Help_Installed_CardLayouts_Note, () => Strings.CardLayout_Default)
                .WithKeywords(() => Strings.Help_Installed_CardLayouts_Keywords)
                .WithPage(typeof(InstalledPage)),

            Topic("installed.groups", () => Strings.Help_Installed_Groups_Title,
                Step(() => Strings.Help_Installed_Groups_Step1,
                    () => Strings.Nav_Installed, () => Strings.Installed_ViewGroups),
                Step(() => Strings.Help_Installed_Groups_Step2,
                    () => Strings.Installed_NewGroupPlaceholder, () => Strings.Installed_AddGroup),
                Step(() => Strings.Help_Installed_Groups_Step3))
                .WithNote(() => Strings.Help_Installed_Groups_Note)
                .WithKeywords(() => Strings.Help_Installed_Groups_Keywords),

            // OPEN-52 N13.
            Topic("installed.groupmenu", () => Strings.Help_Installed_GroupMenu_Title,
                Step(() => Strings.Help_Installed_GroupMenu_Step1, () => Strings.Nav_Installed, () => Strings.Installed_AddToGroup),
                Step(() => Strings.Help_Installed_GroupMenu_Step2, () => Strings.Installed_NewGroupMenu, () => Strings.Installed_RemoveFromGroup))
                .WithNote(() => Strings.Help_Installed_GroupMenu_Note)
                .WithKeywords(() => Strings.Help_Installed_GroupMenu_Keywords),

            // OPEN-57.
            Topic("installed.groupicons", () => Strings.Help_Installed_GroupIcons_Title,
                Step(() => Strings.Help_Installed_GroupIcons_Step1, () => Strings.Installed_ViewGroups, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Installed_GroupIcons_Step2, () => Strings.GroupIcon_None),
                Step(() => Strings.Help_Installed_GroupIcons_Step3, () => Strings.Installed_AddToGroup))
                .WithKeywords(() => Strings.Help_Installed_GroupIcons_Keywords),

            // OPEN-59.
            Topic("installed.groupcolours", () => Strings.Help_Installed_GroupColours_Title,
                Step(() => Strings.Help_Installed_GroupColours_Step1, () => Strings.Installed_ViewGroups, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Installed_GroupColours_Step2),
                Step(() => Strings.Help_Installed_GroupColours_Step3, () => Strings.Installed_AddToGroup))
                .WithKeywords(() => Strings.Help_Installed_GroupColours_Keywords),

            // OPEN-52 N3.
            Topic("installed.notes", () => Strings.Help_Installed_Notes_Title,
                Step(() => Strings.Help_Installed_Notes_Step1, () => Strings.Nav_Installed, () => Strings.Installed_NoteAdd),
                Step(() => Strings.Help_Installed_Notes_Step2))
                .WithKeywords(() => Strings.Help_Installed_Notes_Keywords),

            Topic("installed.disable", () => Strings.Help_Installed_Disable_Title,
                Step(() => Strings.Help_Installed_Disable_Step1, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Installed_Disable_Step2),
                Step(() => Strings.Help_Installed_Disable_Step3))
                .WithNote(() => Strings.Help_Installed_Disable_Note)
                .WithKeywords(() => Strings.Help_Installed_Disable_Keywords),

            Topic("installed.addons", () => Strings.Help_Installed_Addons_Title,
                Step(() => Strings.Help_Installed_Addons_Step1, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Installed_Addons_Step2, () => Strings.Installed_Remove, () => Strings.Installed_RemoveAddonsToo),
                Step(() => Strings.Help_Installed_Addons_Step3, () => Strings.Disable_CascadeDisable))
                .WithNote(() => Strings.Help_Installed_Addons_Note)
                .WithKeywords(() => Strings.Help_Installed_Addons_Keywords),

            Topic("installed.addonupdate", () => Strings.Help_Installed_AddonUpdate_Title,
                Step(() => Strings.Help_Installed_AddonUpdate_Step1, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Installed_AddonUpdate_Step2, () => Strings.ModUpdate_Update, () => Strings.AddonImpact_UpdateBoth, () => Strings.AddonImpact_ModOnly),
                Step(() => Strings.Help_Installed_AddonUpdate_Step3))
                .WithNote(() => Strings.Help_Installed_AddonUpdate_Note, () => Strings.Installed_UpdateSelected)
                .WithKeywords(() => Strings.Help_Installed_AddonUpdate_Keywords),

            Topic("installed.addonfamily", () => Strings.Help_Installed_AddonFamily_Title,
                Step(() => Strings.Help_Installed_AddonFamily_Step1,
                    () => Strings.Nav_Installed, () => Strings.Filter_More, () => Strings.Filter_HasInstalledAddons,
                    () => Strings.Filter_ShowHeader),
                Step(() => Strings.Help_Installed_AddonFamily_Step2))
                .WithKeywords(() => Strings.Help_Installed_AddonFamily_Keywords),

            Topic("installed.disablemany", () => Strings.Help_Installed_DisableMany_Title,
                Step(() => Strings.Help_Installed_DisableMany_Step1,
                    () => Strings.Nav_Installed, () => Strings.Installed_MultiSelect),
                Step(() => Strings.Help_Installed_DisableMany_Step2, () => Strings.Installed_DisableSelected))
                .WithNote(() => Strings.Help_Installed_DisableMany_Note, () => Strings.Installed_ViewGroups)
                .WithKeywords(() => Strings.Help_Installed_DisableMany_Keywords),

            Topic("installed.undo", () => Strings.Help_Installed_Undo_Title,
                Step(() => Strings.Help_Installed_Undo_Step1,
                    () => Strings.Nav_Installed, () => Strings.Installed_Undo),
                Step(() => Strings.Help_Installed_Undo_Step2))
                .WithKeywords(() => Strings.Help_Installed_Undo_Keywords),

            Topic("installed.remove", () => Strings.Help_Installed_Remove_Title,
                Step(() => Strings.Help_Installed_Remove_Step1,
                    () => Strings.Nav_Installed, () => Strings.Installed_Remove),
                Step(() => Strings.Help_Installed_Remove_Step2))
                .WithNote(() => Strings.Help_Installed_Remove_Note)
                .WithKeywords(() => Strings.Help_Installed_Remove_Keywords),

            // OPEN-60.
            Topic("installed.cleanprofiles", () => Strings.Help_Installed_CleanProfiles_Title,
                Step(() => Strings.Help_Installed_CleanProfiles_Step1, () => Strings.Nav_Installed, () => Strings.Nav_ModLists),
                Step(() => Strings.Help_Installed_CleanProfiles_Step2),
                Step(() => Strings.Help_Installed_CleanProfiles_Step3, () => Strings.ProfileClean_ReportTitle))
                .WithNote(() => ProfileCleanOffer.KeepsContent() ? Strings.Help_Installed_CleanProfiles_NoteKept : Strings.Help_Installed_CleanProfiles_Note, () => Strings.Nav_Options, () => Strings.Profiles_Header)
                .WithKeywords(() => Strings.Help_Installed_CleanProfiles_Keywords),

            // OPEN-53 N9.
            Topic("installed.link", () => Strings.Help_Installed_Link_Title,
                Step(() => Strings.Help_Installed_Link_Step1, () => Strings.Nav_Installed, () => Strings.ModLink_Menu),
                Step(() => Strings.Help_Installed_Link_Step2, () => Strings.ModLink_Button),
                Step(() => Strings.Help_Installed_Link_Step3, () => Strings.ModLink_AddonMenu))
                .WithNote(() => Strings.Help_Installed_Link_Note, () => Strings.ModUpdate_ClearOverride, () => Strings.Installed_DetailsAndVersions)
                .WithKeywords(() => Strings.Help_Installed_Link_Keywords),

            Topic("installed.downgrade", () => Strings.Help_Installed_Downgrade_Title,
                Step(() => Strings.Help_Installed_Downgrade_Step1,
                    () => Strings.Nav_Installed, () => Strings.Installed_DetailsAndVersions),
                Step(() => Strings.Help_Installed_Downgrade_Step2, () => Strings.ModUpdate_ShowAll),
                Step(() => Strings.Help_Installed_Downgrade_Step3, () => Strings.ModUpdate_Downgrade))
                .WithNote(() => Strings.Help_Installed_Downgrade_Note)
                .WithKeywords(() => Strings.Help_Installed_Downgrade_Keywords),

            Topic("installed.sortout", () => Strings.Help_Installed_SortOut_Title,
                Step(() => Strings.Help_Installed_SortOut_Step1, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Installed_SortOut_Step2, () => Strings.Installed_SortOut))
                .WithNote(() => Strings.Help_Installed_SortOut_Note)
                .WithKeywords(() => Strings.Help_Installed_SortOut_Keywords),
        ]),

        new("modlists", () => Strings.Nav_ModLists, SymbolRegular.AppsList24, typeof(ModListsPage),
        [
            Topic("modlists.capture", () => Strings.Help_ModLists_Capture_Title,
                Step(() => Strings.Help_ModLists_Capture_Step1, () => Strings.Nav_ModLists),
                Step(() => Strings.Help_ModLists_Capture_Step2,
                    () => Strings.ModLists_NewList, () => Strings.ModLists_NewFromInstalled))
                .WithNote(() => Strings.Help_ModLists_Capture_Note)
                .WithKeywords(() => Strings.Help_ModLists_Capture_Keywords),

            Topic("modlists.apply", () => Strings.Help_ModLists_Apply_Title,
                Step(() => Strings.Help_ModLists_Apply_Step1,
                    () => Strings.Nav_ModLists, () => Strings.ModLists_SavedHeader),
                Step(() => Strings.Help_ModLists_Apply_Step2, () => Strings.ModLists_PreviewToApply),
                Step(() => Strings.Help_ModLists_Apply_Step3, () => Strings.ModLists_Apply))
                .WithNote(ByMode(() => Strings.Help_ModLists_Apply_Note, () => Strings.Help_ModLists_Apply_Note_Monitor))
                .WithKeywords(() => Strings.Help_ModLists_Apply_Keywords),

            Topic("modlists.pin", () => Strings.Help_ModLists_Pin_Title,
                Step(() => Strings.Help_ModLists_Pin_Step1,
                    () => Strings.Nav_Installed, () => Strings.Installed_Pin),
                Step(() => Strings.Help_ModLists_Pin_Step2, () => Strings.Installed_Unpin))
                .WithKeywords(() => Strings.Help_ModLists_Pin_Keywords)
                .WithPage(typeof(InstalledPage)),

            Topic("modlists.edit", () => Strings.Help_ModLists_Edit_Title,
                Step(() => Strings.Help_ModLists_Edit_Step1,
                    () => Strings.Nav_ModLists, () => Strings.ModLists_AddMods),
                Step(() => Strings.Help_ModLists_Edit_Step2, () => Strings.Common_Save),
                Step(() => Strings.Help_ModLists_Edit_Step3, () => Strings.ModLists_Apply))
                .WithNote(() => Strings.Help_ModLists_Edit_Note, () => Strings.ModLists_MakeCopy)
                .WithKeywords(() => Strings.Help_ModLists_Edit_Keywords),

            // OPEN-87 Part B.
            Topic("modlists.follow", () => Strings.Help_ModLists_Follow_Title,
                Step(() => Strings.Help_ModLists_Follow_Step1),
                Step(() => Strings.Help_ModLists_Follow_Step2, () => Strings.Nav_ServerMap))
                .WithNote(() => Strings.Help_ModLists_Follow_Note, () => Strings.Options_ListsFollowHeader, () => Strings.Nav_Options)
                .WithKeywords(() => Strings.Help_ModLists_Follow_Keywords),

            Topic("modlists.share", () => Strings.Help_ModLists_Share_Title,
                Step(() => Strings.Help_ModLists_Share_Step1,
                    () => Strings.Nav_ModLists, () => Strings.ModLists_Export),
                Step(() => Strings.Help_ModLists_Share_Step2,
                    () => Strings.ModLists_ImportFile, () => Strings.Nav_ModLists),
                Step(() => Strings.Help_ModLists_Share_Step3,
                    () => Strings.ModLists_PreviewToApply, () => Strings.ModLists_Apply))
                .WithNote(() => Strings.Help_ModLists_Share_Note)
                .WithKeywords(() => Strings.Help_ModLists_Share_Keywords),

            Topic("modlists.spmod", () => Strings.Help_ModLists_SpMod_Title,
                Step(() => Strings.Help_ModLists_SpMod_Step1,
                    () => Strings.Nav_ModLists, () => Strings.ModLists_ImportFromSpMod),
                Step(() => Strings.Help_ModLists_SpMod_Step2,
                    () => Strings.SpModImport_Read, () => Strings.SpModImport_FindLists),
                Step(() => Strings.Help_ModLists_SpMod_Step3, () => Strings.SpModImport_Create),
                Step(() => Strings.Help_ModLists_SpMod_Step4,
                    () => Strings.ModLists_PreviewToApply, () => Strings.ModLists_Apply))
                .WithNote(() => Strings.Help_ModLists_SpMod_Note,
                    () => LocalizationService.Text(Strings.SpModImport_UseVersionsForFormat, "…"),
                    () => Strings.ModLists_RefreshFromSpMod)
                .WithKeywords(() => Strings.Help_ModLists_SpMod_Keywords),

            Topic("modlists.server", () => Strings.Help_ModLists_Server_Title,
                Step(() => Strings.Help_ModLists_Server_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_SectionPages,
                    () => Strings.Options_ServerMapHeader),
                Step(() => Strings.Help_ModLists_Server_Step2,
                    () => Strings.Options_ServerMapConnectionHeader, () => Strings.Options_Connect),
                Step(() => Strings.Help_ModLists_Server_Step3,
                    () => Strings.Nav_ServerMap, () => Strings.Common_ReviewAndInstall),
                Step(() => Strings.Help_ModLists_Server_Step4, () => Strings.ModLists_Apply))
                .WithNote(() => Strings.Help_ModLists_Server_Note)
                .WithKeywords(() => Strings.Help_ModLists_Server_Keywords)
                .WithPage(typeof(OptionsPage)),

            Topic("modlists.undo", () => Strings.Help_ModLists_Undo_Title,
                Step(() => Strings.Help_ModLists_Undo_Step1,
                    () => Strings.Nav_ModLists,
                    () => LocalizationService.Text(Strings.ModLists_UndoLabelFormat, "…")),
                Step(() => Strings.Help_ModLists_Undo_Step2))
                .WithKeywords(() => Strings.Help_ModLists_Undo_Keywords),
        ]),
        new("configs", () => Strings.Nav_Configs, SymbolRegular.EditSettings24, typeof(ConfigsPage),
        [
            Topic("configs.edit", () => Strings.Help_Configs_Edit_Title,
                Step(() => Strings.Help_Configs_Edit_Step1, () => Strings.Nav_Configs),
                Step(() => Strings.Help_Configs_Edit_Step2, () => Strings.Configs_ViewRaw),
                Step(() => Strings.Help_Configs_Edit_Step3, () => Strings.Common_Save))
                .WithNote(() => Strings.Help_Configs_Edit_Note, () => Strings.Configs_Revert)
                .WithKeywords(() => Strings.Help_Configs_Edit_Keywords),

            Topic("configs.policy", () => Strings.Help_Configs_Policy_Title,
                Step(() => Strings.Help_Configs_Policy_Step1, () => Strings.Nav_Configs),
                Step(() => Strings.Help_Configs_Policy_Step2,
                    () => Strings.Configs_UpdatePolicyLabel, () => Strings.ConfigPolicy_Merge,
                    () => Strings.ConfigPolicy_KeepMine, () => Strings.ConfigPolicy_TakeNew))
                .WithNote(() => Strings.Help_Configs_Policy_Note)
                .WithKeywords(() => Strings.Help_Configs_Policy_Keywords),

            Topic("configs.original", () => Strings.Help_Configs_Original_Title,
                Step(() => Strings.Help_Configs_Original_Step1,
                    () => Strings.Nav_Configs, () => Strings.Configs_ResetSetting),
                Step(() => Strings.Help_Configs_Original_Step2, () => Strings.Configs_ResetSetting, () => Strings.Common_Save))
                .WithNote(() => Strings.Help_Configs_Original_Note, () => Strings.Configs_TagShippedDefault)
                .WithKeywords(() => Strings.Help_Configs_Original_Keywords),

            Topic("configs.leftover", () => Strings.Help_Configs_Leftover_Title,
                Step(() => Strings.Help_Configs_Leftover_Step1,
                    () => Strings.Nav_Configs, () => Strings.Filter_ConfigOther),
                Step(() => Strings.Help_Configs_Leftover_Step2, () => Strings.Configs_SectionUnclaimed))
                .WithNote(() => Strings.Help_Configs_Leftover_Note)
                .WithKeywords(() => Strings.Help_Configs_Leftover_Keywords),
        ]),

        new("dependencies", () => Strings.Nav_Dependencies, SymbolRegular.Branch24, typeof(DependenciesPage),
        [
            Topic("dependencies.upgrade", () => Strings.Help_Dependencies_Upgrade_Title,
                Step(() => Strings.Help_Dependencies_Upgrade_Step1, () => Strings.Nav_Dependencies, () => Strings.Upgrade_Header),
                Step(() => Strings.Help_Dependencies_Upgrade_Step2, () => Strings.Upgrade_Target))
                .WithNote(() => Strings.Help_Dependencies_Upgrade_Note)
                .WithKeywords(() => Strings.Help_Dependencies_Upgrade_Keywords),

            Topic("dependencies.conflicts", () => Strings.Help_Dependencies_Conflicts_Title,
                Step(() => Strings.Help_Dependencies_Conflicts_Step1,
                    () => Strings.Nav_Dependencies, () => Strings.Conflicts_Header),
                Step(() => Strings.Help_Dependencies_Conflicts_Step2,
                    () => Strings.Conflicts_KindDuplicatePlugin, () => Strings.Conflicts_KindDuplicateServerMod,
                    () => Strings.Conflicts_KindDifferentCopies),
                Step(() => Strings.Help_Dependencies_Conflicts_Step3, () => Strings.Dependencies_Refresh))
                .WithNote(() => Strings.Help_Dependencies_Conflicts_Note)
                .WithKeywords(() => Strings.Help_Dependencies_Conflicts_Keywords),

            Topic("dependencies.keep", () => Strings.Help_Dependencies_Keep_Title,
                Step(() => Strings.Help_Dependencies_Keep_Step1,
                    () => Strings.Conflicts_Header, () => Strings.Conflicts_KeepThis),
                Step(() => Strings.Help_Dependencies_Keep_Step2),
                Step(() => Strings.Help_Dependencies_Keep_Step3, () => Strings.Nav_Installed))
                .WithNote(() => Strings.Help_Dependencies_Keep_Note, () => Strings.Conflicts_KeepThis)
                .WithKeywords(() => Strings.Help_Dependencies_Keep_Keywords),

            Topic("dependencies.spot", () => Strings.Help_Dependencies_Spot_Title,
                Step(() => Strings.Help_Dependencies_Spot_Step1,
                    () => Strings.Nav_Installed, () => Strings.Nav_Dependencies),
                Step(() => Strings.Help_Dependencies_Spot_Step2, () => Strings.Filter_HasConflicts),
                Step(() => Strings.Help_Dependencies_Spot_Step3, () => Strings.Nav_Profile))
                .WithKeywords(() => Strings.Help_Dependencies_Spot_Keywords)
                .WithPage(typeof(InstalledPage)),

            Topic("dependencies.check", () => Strings.Help_Dependencies_Check_Title,
                Step(() => Strings.Help_Dependencies_Check_Step1,
                    () => Strings.Nav_Dependencies, () => Strings.Dependencies_Header),
                Step(() => Strings.Help_Dependencies_Check_Step2),
                Step(() => Strings.Help_Dependencies_Check_Step3, () => Strings.Dependencies_Refresh))
                .WithKeywords(() => Strings.Help_Dependencies_Check_Keywords),
        ]),

        // OPEN-12 F8: Diagnose logs.
        new("diagnose", () => Strings.Nav_Diagnose, SymbolRegular.DocumentSearch24, typeof(DiagnosePage),
        [
            Topic("diagnose.read", () => Strings.Help_Diagnose_Read_Title,
                Step(() => Strings.Help_Diagnose_Read_Step1, () => Strings.Nav_Diagnose),
                Step(() => Strings.Help_Diagnose_Read_Step2, () => Strings.Diagnose_ShowMod),
                Step(() => Strings.Help_Diagnose_Read_Step3, () => Strings.Diagnose_Refresh))
                .WithNote(() => Strings.Help_Diagnose_Read_Note, () => Strings.Diagnose_CopyReport)
                .WithKeywords(() => Strings.Help_Diagnose_Read_Keywords),

            // OPEN-54 N30.
            Topic("diagnose.crashbar", () => Strings.Help_Diagnose_CrashBar_Title,
                Step(() => Strings.Help_Diagnose_CrashBar_Step1),
                Step(() => Strings.Help_Diagnose_CrashBar_Step2, () => Strings.Nav_Diagnose, () => Strings.Diagnose_ShowMod))
                .WithNote(() => Strings.Help_Diagnose_CrashBar_Note)
                .WithKeywords(() => Strings.Help_Diagnose_CrashBar_Keywords),

            // OPEN-54 N31.
            Topic("diagnose.serverstopped", () => Strings.Help_Diagnose_ServerStopped_Title,
                Step(() => Strings.Help_Diagnose_ServerStopped_Step1, () => Strings.Nav_Diagnose),
                Step(() => Strings.Help_Diagnose_ServerStopped_Step2))
                .WithKeywords(() => Strings.Help_Diagnose_ServerStopped_Keywords),

            // OPEN-54 N32.
            Topic("diagnose.fika", () => Strings.Help_Diagnose_Fika_Title,
                Step(() => Strings.Help_Diagnose_Fika_Step1, () => Strings.Nav_Diagnose),
                Step(() => Strings.Help_Diagnose_Fika_Step2))
                .WithNote(() => Strings.Help_Diagnose_Fika_Note)
                .WithKeywords(() => Strings.Help_Diagnose_Fika_Keywords),

            // OPEN-52 N29.
            Topic("diagnose.profilefix", () => Strings.Help_Diagnose_ProfileFix_Title,
                Step(() => Strings.Help_Diagnose_ProfileFix_Step1, () => Strings.Nav_Diagnose),
                Step(() => Strings.Help_Diagnose_ProfileFix_Step2))
                .WithNote(() => Strings.Help_Diagnose_ProfileFix_Note)
                .WithKeywords(() => Strings.Help_Diagnose_ProfileFix_Keywords),

            // OPEN-54 N27.
            Topic("diagnose.brokenmod", () => Strings.Help_Diagnose_BrokenMod_Title,
                Step(() => Strings.Help_Diagnose_BrokenMod_Step1, () => Strings.Nav_Diagnose, () => Strings.Search_Start),
                Step(() => Strings.Help_Diagnose_BrokenMod_Step2),
                Step(() => Strings.Help_Diagnose_BrokenMod_Step3, () => Strings.Search_TurnOffFormat.Replace("{0}", "").Trim(), () => Strings.Play_StartServer))
                .WithNote(() => Strings.Help_Diagnose_BrokenMod_Note)
                .WithKeywords(() => Strings.Help_Diagnose_BrokenMod_Keywords),

            // OPEN-54 N27b.
            Topic("diagnose.clientcheck", () => Strings.Help_Diagnose_ClientCheck_Title,
                Step(() => Strings.Help_Diagnose_ClientCheck_Step1, () => Strings.Nav_Diagnose, () => Strings.ClientCheck_Start, () => Strings.ClientCheck_Title),
                Step(() => Strings.Help_Diagnose_ClientCheck_Step2, () => Strings.Diagnose_ShowMod))
                .WithNote(() => Strings.Help_Diagnose_ClientCheck_Note)
                .WithKeywords(() => Strings.Help_Diagnose_ClientCheck_Keywords),

            // OPEN-54 N27c.
            Topic("diagnose.clientsearch", () => Strings.Help_Diagnose_ClientSearch_Title,
                Step(() => Strings.Help_Diagnose_ClientSearch_Step1, () => Strings.Nav_Diagnose, () => Strings.Search_ClientStart, () => Strings.ClientCheck_Title),
                Step(() => Strings.Help_Diagnose_ClientSearch_Step2, () => Strings.Search_AnswerBroke, () => Strings.Search_AnswerWorked, () => Strings.Search_AnswerNotSure))
                .WithNote(() => Strings.Help_Diagnose_ClientSearch_Note)
                .WithKeywords(() => Strings.Help_Diagnose_ClientSearch_Keywords),

            // OPEN-73.
            Topic("diagnose.purgelogs", () => Strings.Help_Diagnose_PurgeLogs_Title,
                Step(() => Strings.Help_Diagnose_PurgeLogs_Step1, () => Strings.Nav_Diagnose, () => Strings.Diagnose_PurgeLogs),
                Step(() => Strings.Help_Diagnose_PurgeLogs_Step2, () => Strings.Diagnose_PurgeAskButton))
                .WithNote(() => Strings.Help_Diagnose_PurgeLogs_Note)
                .WithKeywords(() => Strings.Help_Diagnose_PurgeLogs_Keywords),

            // OPEN-60 C6.
            Topic("diagnose.cleanprofiles", () => Strings.Help_Diagnose_CleanProfiles_Title,
                Step(() => Strings.Help_Diagnose_CleanProfiles_Step1, () => Strings.Nav_Diagnose, () => Strings.Diagnose_CleanProfiles),
                Step(() => Strings.Help_Diagnose_CleanProfiles_Step2, () => Strings.ProfileClean_Clean))
                .WithNote(() => ProfileCleanOffer.KeepsContent() ? Strings.Help_Diagnose_CleanProfiles_NoteKept : Strings.Help_Diagnose_CleanProfiles_Note)
                .WithKeywords(() => Strings.Help_Diagnose_CleanProfiles_Keywords),
        ]),

        new("footprint", () => Strings.Nav_Footprint, SymbolRegular.Scales24, typeof(FootprintPage),
        [
            Topic("footprint.enable", () => Strings.Help_Footprint_Enable_Title,
                Step(() => Strings.Help_Footprint_Enable_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_SectionPages,
                    () => Strings.Options_FootprintHeader),
                Step(() => Strings.Help_Footprint_Enable_Step2, () => Strings.Nav_Footprint))
                .WithKeywords(() => Strings.Help_Footprint_Enable_Keywords)
                .WithPage(typeof(OptionsPage)),

            Topic("footprint.read", () => Strings.Help_Footprint_Read_Title,
                Step(() => Strings.Help_Footprint_Read_Step1, () => Strings.Nav_Footprint),
                Step(() => Strings.Help_Footprint_Read_Step2, () => Strings.Footprint_SortByLabel),
                Step(() => Strings.Help_Footprint_Read_Step3))
                .WithNote(() => Strings.Help_Footprint_Read_Note)
                .WithKeywords(() => Strings.Help_Footprint_Read_Keywords),
        ]),

        new("servermap", () => Strings.Nav_ServerMap, SymbolRegular.ServerSurfaceMultiple16, typeof(ServerMapPage),
        [
            Topic("servermap.enable", () => Strings.Help_ServerMap_Enable_Title,
                Step(() => Strings.Help_ServerMap_Enable_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_SectionPages,
                    () => Strings.Options_ServerMapHeader),
                Step(() => Strings.Help_ServerMap_Enable_Step2, () => Strings.Nav_ServerMap))
                .WithNote(() => Strings.Help_ServerMap_Enable_Note, () => Strings.Sharing_Title)
                .WithKeywords(() => Strings.Help_ServerMap_Enable_Keywords)
                .WithPage(typeof(OptionsPage)),

            Topic("servermap.share", () => Strings.Sharing_Title,
                Step(() => Strings.Help_ServerMap_Share_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_SectionMultiplayer, () => Strings.Sharing_Title),
                Step(() => Strings.Help_ServerMap_Share_Step2),
                Step(() => Strings.Help_ServerMap_Share_Step3))
                .WithNote(() => Strings.Help_ServerMap_Share_Note, () => Strings.Options_ServerMapLanOnly)
                .WithKeywords(() => Strings.Help_ServerMap_Share_Keywords)
                .WithPage(typeof(OptionsPage)),

            Topic("servermap.connect", () => Strings.Help_ServerMap_Connect_Title,
                Step(() => Strings.Help_ServerMap_Connect_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_ServerMapConnectionHeader),
                Step(() => Strings.Help_ServerMap_Connect_Step2, () => Strings.Options_Connect),
                Step(() => Strings.Help_ServerMap_Connect_Step3,
                    () => Strings.ServerMap_ConsentAllow, () => Strings.ServerMap_ConsentDecline),
                Step(() => Strings.Help_ServerMap_Connect_Step4,
                    () => Strings.Nav_ServerMap, () => Strings.Nav_ModLists))
                .WithNote(() => Strings.Help_ServerMap_Connect_Note, () => Strings.Options_TrustCertificate)
                .WithKeywords(() => Strings.Help_ServerMap_Connect_Keywords)
                .WithPage(typeof(OptionsPage)),

            Topic("servermap.publish", () => Strings.Help_ServerMap_Publish_Title,
                Step(() => Strings.Help_ServerMap_Publish_Step1,
                    () => Strings.Nav_ModLists, () => Strings.ModLists_NewFromInstalled),
                Step(() => Strings.Help_ServerMap_Publish_Step2),
                Step(() => Strings.Help_ServerMap_Publish_Step3,
                    () => Strings.Common_Save, () => Strings.ModLists_Publish))
                .WithNote(() => Strings.Help_ServerMap_Publish_Note, () => Strings.ModLists_ApplyOnHeadless)
                .WithKeywords(() => Strings.Help_ServerMap_Publish_Keywords)
                .WithPage(typeof(ModListsPage)),

            Topic("servermap.keepup", () => Strings.Help_ServerMap_KeepUp_Title,
                Step(() => Strings.Help_ServerMap_KeepUp_Step1,
                    () => Strings.Nav_ServerMap, () => Strings.ServerMap_KeepUpTitle,
                    () => Strings.Nav_Options, () => Strings.Options_ServerMapConnectionHeader),
                Step(() => Strings.Help_ServerMap_KeepUp_Step2),
                Step(() => Strings.Help_ServerMap_KeepUp_Step3),
                Step(() => Strings.Help_ServerMap_KeepUp_Step4, () => Strings.Nav_ServerMap))
                .WithNote(() => Strings.Help_ServerMap_KeepUp_Note, () => Strings.Search_ClientStart)
                .WithKeywords(() => Strings.Help_ServerMap_KeepUp_Keywords)
                .WithPage(typeof(ServerMapPage)),
        ]),

        // OPEN-70.
        new("webpages", () => Strings.Nav_WebPages, SymbolRegular.Globe24, typeof(WebPagesPage),
        [
            Topic("webpages.open", () => Strings.Help_WebPages_Open_Title,
                Step(() => Strings.Help_WebPages_Open_Step1, () => Strings.Nav_WebPages),
                Step(() => Strings.Help_WebPages_Open_Step2, () => Strings.WebPages_Open, () => Strings.WebPages_CopyAddress))
                .WithNote(() => Strings.Help_WebPages_Open_Note)
                .WithKeywords(() => Strings.Help_WebPages_Open_Keywords),

            Topic("webpages.hide", () => Strings.Help_WebPages_Hide_Title,
                Step(() => Strings.Help_WebPages_Hide_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_SectionPages,
                    () => Strings.Options_WebPagesHeader))
                .WithKeywords(() => Strings.Help_WebPages_Hide_Keywords)
                .WithPage(typeof(OptionsPage)),
        ]),

        new("downloads", () => Strings.Nav_Downloads, SymbolRegular.ArrowDownload24, typeof(DownloadsPage),
        [
            Topic("downloads.watch", () => Strings.Help_Downloads_Watch_Title,
                Step(ByMode(() => Strings.Help_Downloads_Watch_Step1, () => Strings.Help_Downloads_Watch_Step1_Monitor),
                    () => Strings.Nav_Downloads),
                Step(() => Strings.Help_Downloads_Watch_Step2, () => Strings.Common_Cancel),
                Step(() => Strings.Help_Downloads_Watch_Step3, () => Strings.Downloads_RetryFailed))
                .WithNote(ByMode(() => Strings.Help_Downloads_Watch_Note, () => Strings.Help_Downloads_Watch_Note_Monitor))
                .WithKeywords(() => Strings.Help_Downloads_Watch_Keywords),

            Topic("downloads.where", () => Strings.Help_Downloads_Where_Title,
                Step(() => Strings.Help_Downloads_Where_Step1, () => Strings.Nav_Downloads),
                Step(() => Strings.Help_Downloads_Where_Step2, () => Strings.Downloads_ShowInFolder))
                .WithKeywords(() => Strings.Help_Downloads_Where_Keywords),

            // OPEN-52 N14/N15.
            Topic("downloads.pause", () => Strings.Help_Downloads_Pause_Title,
                Step(() => Strings.Help_Downloads_Pause_Step1, () => Strings.Downloads_Pause, () => Strings.Nav_Downloads),
                Step(() => Strings.Help_Downloads_Pause_Step2, () => Strings.Downloads_Resume))
                .WithNote(() => Strings.Help_Downloads_Pause_Note, () => Strings.Downloads_SpaceDownloadAnyway)
                .WithKeywords(() => Strings.Help_Downloads_Pause_Keywords),

            // OPEN-87 Part A.
            Topic("downloads.server", () => Strings.Help_Downloads_Server_Title,
                Step(() => Strings.Help_Downloads_Server_Step1),
                Step(() => Strings.Help_Downloads_Server_Step2, () => Strings.Downloads_StopServerButton))
                .WithNote(() => Strings.Help_Downloads_Server_Note, () => Strings.Options_ServerRunningHeader, () => Strings.Nav_Options)
                .WithKeywords(() => Strings.Help_Downloads_Server_Keywords),

            // OPEN-84.
            Topic("downloads.editions", () => Strings.Help_Downloads_Editions_Title,
                Step(() => Strings.Help_Downloads_Editions_Step1),
                Step(() => Strings.Help_Downloads_Editions_Step2, () => Strings.Edition_Install))
                .WithNote(() => Strings.Help_Downloads_Editions_Note, () => Strings.ModUpdate_ChangeEdition)
                .WithKeywords(() => Strings.Help_Downloads_Editions_Keywords),
        ]),

        new("monitor", () => Strings.Help_Monitor_Title, SymbolRegular.DocumentSave24, null,
        [
            Topic("monitor.enable", () => Strings.Help_Monitor_Enable_Title,
                Step(() => Strings.Help_Monitor_Enable_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_SectionInstalling),
                Step(() => Strings.Help_Monitor_Enable_Step2,
                    () => Strings.Options_InstallModeHeader, () => Strings.Options_MonitorModeDownloadOnly),
                Step(() => Strings.Help_Monitor_Enable_Step3, () => Strings.Options_MonitorFolderHeader))
                .WithNote(() => Strings.Help_Monitor_Enable_Note)
                .WithKeywords(() => Strings.Help_Monitor_Enable_Keywords)
                .WithPage(typeof(OptionsPage)),

            Topic("monitor.other", () => Strings.Help_Monitor_Other_Title,
                Step(() => Strings.Help_Monitor_Other_Step1),
                Step(() => Strings.Help_Monitor_Other_Step2))
                .WithKeywords(() => Strings.Help_Monitor_Other_Keywords)
                .WithPage(typeof(BrowsePage)),

            Topic("monitor.confirm", () => Strings.Help_Monitor_Confirm_Title,
                Step(() => Strings.Help_Monitor_Confirm_Step1),
                Step(() => Strings.Help_Monitor_Confirm_Step2,
                    () => Strings.Nav_Installed, () => Strings.DownloadConfirm_Confirm),
                Step(() => Strings.Help_Monitor_Confirm_Step3, () => Strings.Installed_ConfirmDownload))
                .WithNote(() => Strings.Help_Monitor_Confirm_Note, () => Strings.Options_MonitorConfirmHeader)
                .WithKeywords(() => Strings.Help_Monitor_Confirm_Keywords)
                .WithPage(typeof(InstalledPage)),
        ]),

        new("updates", () => Strings.Options_UpdateNotificationsHeader, SymbolRegular.Alert24, null,
        [
            Topic("updates.enable", () => Strings.Help_Updates_Enable_Title,
                Step(() => Strings.Help_Updates_Enable_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_SectionUpdates,
                    () => Strings.Options_UpdateNotificationsHeader),
                Step(() => Strings.Help_Updates_Enable_Step2, () => Strings.Options_UpdateIntervalHeader),
                Step(() => Strings.Help_Updates_Enable_Step3, () => Strings.Options_UpdateCheckNow))
                .WithNote(() => Strings.Help_Updates_Enable_Note, () => Strings.Nav_Installed)
                .WithKeywords(() => Strings.Help_Updates_Enable_Keywords)
                .WithPage(typeof(OptionsPage)),

            Topic("updates.tray", () => Strings.Help_Updates_Tray_Title,
                Step(() => Strings.Help_Updates_Tray_Step1,
                    () => Strings.Options_UpdateNotificationsHeader, () => Strings.Options_TrayTitle),
                Step(() => Strings.Help_Updates_Tray_Step2),
                Step(() => Strings.Help_Updates_Tray_Step3, () => Strings.Tray_Quit))
                .WithKeywords(() => Strings.Help_Updates_Tray_Keywords)
                .WithPage(typeof(OptionsPage)),
        ]),

        new("appupdate", () => Strings.Nav_AppUpdate, SymbolRegular.ArrowCircleUp24, typeof(AppUpdatePage),
        [
            Topic("appupdate.update", () => Strings.Help_AppUpdate_Update_Title,
                Step(() => Strings.Help_AppUpdate_Update_Step1,
                    () => Strings.MainWindow_SeeWhatsNew, () => Strings.Nav_AppUpdate),
                Step(() => Strings.Help_AppUpdate_Update_Step2, () => Strings.AppUpdate_DownloadAndInstall),
                Step(() => Strings.Help_AppUpdate_Update_Step3))
                .WithNote(() => Strings.Help_AppUpdate_Update_Note, () => Strings.AppUpdate_CheckNow)
                .WithKeywords(() => Strings.Help_AppUpdate_Update_Keywords),

            Topic("appupdate.history", () => Strings.Help_AppUpdate_History_Title,
                Step(() => Strings.Help_AppUpdate_History_Step1,
                    () => Strings.Nav_AppUpdate, () => Strings.AppUpdate_VersionHistoryHeader, () => Strings.AppUpdate_RunningBadge),
                Step(() => Strings.Help_AppUpdate_History_Step2))
                .WithKeywords(() => Strings.Help_AppUpdate_History_Keywords)
                .WithPage(typeof(AppUpdatePage)),
        ]),

        new(OptionsSectionId, () => Strings.Nav_Options, SymbolRegular.Settings24, typeof(OptionsPage),
        [
            // OPEN-72.
            Topic("options.sidebar", () => Strings.Help_Options_Sidebar_Title,
                Step(() => Strings.Help_Options_Sidebar_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_SectionPages),
                Step(() => Strings.Help_Options_Sidebar_Step2))
                .WithNote(() => Strings.Help_Options_Sidebar_Note)
                .WithKeywords(() => Strings.Help_Options_Sidebar_Keywords)
                .WithPage(typeof(OptionsPage)),

            // OPEN-76.
            Topic("options.spmodaccount", () => Strings.Help_Options_SpModAccount_Title,
                Step(() => Strings.Help_Options_SpModAccount_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_SectionGeneral,
                    () => Strings.SpModAccount_SignIn, () => Strings.Options_SpModAccountHeader),
                Step(() => Strings.Help_Options_SpModAccount_Step2))
                .WithNote(() => Strings.Help_Options_SpModAccount_Note, () => Strings.SpModAccount_SignOut)
                .WithKeywords(() => Strings.Help_Options_SpModAccount_Keywords)
                .WithPage(typeof(OptionsPage)),

            // OPEN-102.
            Topic(SpModRequestsTopicId, () => Strings.Help_Options_Requests_Title,
                Step(() => Strings.Help_Options_Requests_Step1,
                    () => SpModBudget.Stops.ToString("N0")),
                Step(() => Strings.Help_Options_Requests_Step2, () => SpModBudget.AutomaticStops.ToString("N0")),
                Step(() => Strings.Help_Options_Requests_Step3,
                    () => SpModBudget.AsksFrom.ToString("N0"), () => SpModBudget.Stops.ToString("N0")),
                Step(() => Strings.Help_Options_Requests_Minute,
                    () => SpModMinute.AutomaticWaits.ToString("N0"), () => SpModMinute.Waits.ToString("N0")),
                Step(() => Strings.Help_Options_Requests_Step4,
                    () => Strings.Nav_Options, () => Strings.Options_UsageHeader, () => Strings.Options_UsageNetworkTitle,
                    () => SpModBudget.Overflow.ToString("N0")),
                Step(() => Strings.Help_Options_Requests_Off,
                    () => Strings.Options_DebugModeHeader, () => Strings.Options_UsageHeader, () => Strings.Options_UsageSendTitle))
                .WithNote(() => Strings.Help_Options_Requests_Note)
                .WithKeywords(() => Strings.Help_Options_Requests_Keywords)
                .WithPage(typeof(OptionsPage))
                .WithOpen(AppNavigation.ShowSpModUsage),

            Topic("options.language", () => Strings.Help_Options_Language_Title,
                Step(() => Strings.Help_Options_Language_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_SectionGeneral,
                    () => Strings.Options_Language_Header),
                Step(() => Strings.Help_Options_Language_Step2))
                .WithNote(() => Strings.Help_Options_Language_Note, () => Strings.Help_ReportProblem)
                .WithKeywords(() => Strings.Help_Options_Language_Keywords),

            Topic("options.theme", () => Strings.Help_Options_Theme_Title,
                Step(() => Strings.Help_Options_Theme_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_AppearanceHeader,
                    () => Strings.Options_ThemeFollowSystem, () => Strings.Options_ThemeLight,
                    () => Strings.Options_ThemeDark),
                Step(() => Strings.Help_Options_Theme_Step2, () => Strings.Options_ThemeCustomise))
                .WithNote(() => Strings.Help_Options_Theme_Note,
                    () => Strings.ThemeEditor_Export, () => Strings.Options_ThemeCustomise, () => Strings.ThemeEditor_Import)
                .WithKeywords(() => Strings.Help_Options_Theme_Keywords),

            Topic("options.uiscale", () => Strings.Help_Options_UiScale_Title,
                Step(() => Strings.Help_Options_UiScale_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_SectionGeneral, () => Strings.Options_UiScaleHeader),
                Step(() => Strings.Help_Options_UiScale_Step2,
                    () => LocalizationService.Text(Strings.Options_UiScaleMatchWindows, UiScale.WindowsTextSize)),
                Step(() => Strings.Help_Options_UiScale_Step3))
                .WithNote(() => Strings.Help_Options_UiScale_Note)
                .WithKeywords(() => Strings.Help_Options_UiScale_Keywords)
                .WithPage(typeof(OptionsPage)),

            // OPEN-52 N24.
            Topic("options.animations", () => Strings.Help_Options_Animations_Title,
                Step(() => Strings.Help_Options_Animations_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_AppearanceHeader, () => Strings.Options_AnimationsHeader),
                Step(() => Strings.Help_Options_Animations_Step2,
                    () => Strings.Options_AnimationsFollowWindows, () => Strings.Options_AnimationsOn, () => Strings.Options_AnimationsOff))
                .WithKeywords(() => Strings.Help_Options_Animations_Keywords),

            Topic("options.role", () => Strings.Help_Options_Role_Title,
                Step(() => Strings.Help_Options_Role_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_SectionMultiplayer,
                    () => Strings.Options_MachineRoleHeader),
                Step(() => Strings.Help_Options_Role_Step2,
                    () => Strings.Options_PlaysHereTitle, () => Strings.Options_HeadlessTitle))
                .WithNote(() => Strings.Help_Options_Role_Note, () => Strings.Options_HeadlessLauncherHeader)
                .WithKeywords(() => Strings.Help_Options_Role_Keywords),
        ]),

        new(ProblemsSectionId, () => Strings.Help_Problems_Title, SymbolRegular.Wrench24, null,
        [
            Topic("problems.notloading", () => Strings.Help_Problems_NotLoading_Title,
                Step(() => Strings.Help_Problems_NotLoading_Step1,
                    () => Strings.Nav_Dependencies, () => Strings.Conflicts_Header),
                Step(() => Strings.Help_Problems_NotLoading_Step2, () => Strings.Dependencies_Header),
                Step(() => Strings.Help_Problems_NotLoading_Step3, () => Strings.Nav_Installed))
                .WithNote(() => Strings.Help_Problems_NotLoading_Note, () => Strings.Nav_Browse)
                .WithKeywords(() => Strings.Help_Problems_NotLoading_Keywords)
                .WithPage(typeof(DependenciesPage)),

            Topic("problems.greyed", () => Strings.Help_Problems_Greyed_Title,
                Step(() => Strings.Help_Problems_Greyed_Step1, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Problems_Greyed_Step2))
                .WithPage(typeof(InstalledPage))
                .WithKeywords(() => Strings.Help_Problems_Greyed_Keywords),

            Topic("problems.closespt", () => Strings.Help_Problems_CloseSpt_Title,
                Step(() => Strings.Help_Problems_CloseSpt_Step1),
                Step(() => Strings.Help_Problems_CloseSpt_Step2))
                .WithNote(() => Strings.Help_Problems_CloseSpt_Note)
                .WithKeywords(() => Strings.Help_Problems_CloseSpt_Keywords),

            Topic("problems.partial", () => Strings.Help_Problems_Partial_Title,
                Step(() => Strings.Help_Problems_Partial_Step1, () => Strings.Nav_Installed),
                Step(() => Strings.Help_Problems_Partial_Step2,
                    () => Strings.Installed_DetailsAndVersions, () => Strings.ModUpdate_Redownload,
                    () => Strings.Installed_Remove))
                .WithNote(() => Strings.Help_Problems_Partial_Note)
                .WithPage(typeof(InstalledPage))
                .WithKeywords(() => Strings.Help_Problems_Partial_Keywords),

            Topic("problems.notifications", () => Strings.Help_Problems_Notifications_Title,
                Step(() => Strings.Help_Problems_Notifications_Step1,
                    () => Strings.Nav_Options, () => Strings.Options_UpdateNotificationsHeader,
                    () => Strings.Options_UpdateCheckNow),
                Step(() => Strings.Help_Problems_Notifications_Step2),
                Step(() => Strings.Help_Problems_Notifications_Step3))
                .WithPage(typeof(OptionsPage))
                .WithKeywords(() => Strings.Help_Problems_Notifications_Keywords),

            Topic("problems.appupdate", () => Strings.Help_Problems_AppUpdate_Title,
                Step(() => Strings.Help_Problems_AppUpdate_Step1),
                Step(() => Strings.Help_Problems_AppUpdate_Step2, () => Strings.Nav_AppUpdate))
                .WithNote(() => Strings.Help_Problems_AppUpdate_Note)
                .WithPage(typeof(AppUpdatePage))
                .WithKeywords(() => Strings.Help_Problems_AppUpdate_Keywords),

            Topic("problems.report", () => Strings.Help_Problems_Report_Title,
                Step(() => Strings.Help_Problems_Report_Step1, () => Strings.Help_ReportProblem),
                Step(() => Strings.Help_Problems_Report_Step2, () => Strings.ReportProblem_OpenIssues),
                Step(() => Strings.Help_Problems_Report_Step3),
                Step(() => Strings.Help_Problems_Report_Step4,
                    () => Strings.Options_DebugModeHeader, () => Strings.Nav_Options))
                .WithNote(() => Strings.Help_Problems_Report_Note)
                .WithKeywords(() => Strings.Help_Problems_Report_Keywords),
        ]),
    ];

    public const string StartSectionId = "start";

    public const string ProblemsSectionId = "problems";

    public const string OptionsSectionId = "options";

    public const string SpModRequestsTopicId = "options.requests";

    // The app's issues tab on sp-mod.com - where Report a problem goes.
    public static string IssuesUrl => SelfMod.ModPageUrl + "#issues";

    // The section the "?" opens for a page: its own, or Getting started for a page that has none.
    public static string SectionIdFor(Type? pageType) =>
        Sections.FirstOrDefault(s => pageType is not null && s.PageType == pageType)?.Id ?? StartSectionId;

    //
    // A string that reads differently in Monitor mode (R6), so an install step describes the buttons
    // the reader is actually looking at. Both forms are handed the same labels, so they must use the
    // same placeholders. Read on every get - the Help view models are refreshed when the mode changes.
    //
    private static Func<string> ByMode(Func<string> install, Func<string> downloadOnly) =>
        () => AppServices.ModPageGate.IsDownloadOnly ? downloadOnly() : install();

    // The sidebar name of a page Open can go to, so the button reads "Open Installed" in any language.
    public static string PageName(Type page) => page.Name switch
    {
        nameof(ProfilePage) => Strings.Nav_Profile,
        nameof(ServerPage) => Strings.Nav_Server,
        nameof(BrowsePage) => Strings.Nav_Browse,
        nameof(InstalledPage) => Strings.Nav_Installed,
        nameof(ModListsPage) => Strings.Nav_ModLists,
        nameof(ConfigsPage) => Strings.Nav_Configs,
        nameof(DependenciesPage) => Strings.Nav_Dependencies,
        nameof(FootprintPage) => Strings.Nav_Footprint,
        nameof(ServerMapPage) => Strings.Nav_ServerMap,
        nameof(DownloadsPage) => Strings.Nav_Downloads,
        nameof(AppUpdatePage) => Strings.Nav_AppUpdate,
        nameof(OptionsPage) => Strings.Nav_Options,
        _ => page.Name,
    };

    // Whether a page can be opened right now. The two optional pages are out of the sidebar until
    // switched on, and sending someone to a page they can't see from the sidebar would only confuse -
    // their "Turn this page on" how-to goes to Options instead.
    public static bool CanOpen(Type page) =>
        page != typeof(FootprintPage) && page != typeof(ServerMapPage)
        || (page == typeof(FootprintPage) ? AppServices.FootprintGate.IsPageEnabled : AppServices.ServerMap.IsPageEnabled);

    private static HelpTopic Topic(string id, Func<string> title, params HelpStep[] steps) =>
        new(id, title, steps);

    private static HelpStep Step(Func<string> format, params Func<string>[] labels) =>
        new(format, labels);
}

// One sidebar page's worth of how-tos, or Getting started. PageType is the page the "?" opens this
// section from; null for a section that isn't a page.
internal sealed record HelpSection(
    string Id,
    Func<string> Title,
    SymbolRegular Icon,
    Type? PageType,
    IReadOnlyList<HelpTopic> Topics);

internal sealed record HelpTopic(string Id, Func<string> Title, IReadOnlyList<HelpStep> Steps)
{
    public HelpStep? Note { get; private init; }

    // Other words people type for this - "uninstall" for Remove. Searched with the title, never shown.
    public Func<string>? Keywords { get; private init; }

    // The page Open takes the reader to, when it isn't the section's own. Null with PageSet means none.
    public Type? Page { get; private init; }

    public Action? Open { get; private init; }

    public bool PageSet { get; private init; }

    public HelpTopic WithNote(Func<string> format, params Func<string>[] labels) =>
        this with { Note = new HelpStep(format, labels) };

    public HelpTopic WithKeywords(Func<string> keywords) => this with { Keywords = keywords };

    public HelpTopic WithPage(Type? page) => this with { Page = page, PageSet = true };

    // Where on that page the Open button goes, when it isn't the top.
    public HelpTopic WithOpen(Action open) => this with { Open = open };
}

internal sealed record HelpStep(Func<string> Format, IReadOnlyList<Func<string>> Labels);

// The pieces a step renders as: plain text, and the control labels it names in bold.
internal readonly record struct HelpRun(string Text, bool IsLabel);

internal static class HelpText
{
    //
    // Splits "Press {0}, then {1}." into runs, the placeholders replaced by their labels.
    //
    // Done by hand rather than with string.Format so the labels can come out bold, and so a
    // translation whose placeholders don't match what the catalog passes shows the text it has
    // instead of throwing. The test that every translation keeps English's placeholders is what
    // stops that happening; this only keeps it from taking the page down if it ever does.
    //
    public static IReadOnlyList<HelpRun> Runs(HelpStep step)
    {
        var format = step.Format();
        var runs = new List<HelpRun>();
        var text = new System.Text.StringBuilder();
        var i = 0;

        while (i < format.Length)
        {
            var c = format[i];

            if (c == '{' && i + 1 < format.Length && format[i + 1] == '{')
            {
                text.Append('{');
                i += 2;
                continue;
            }

            if (c == '}' && i + 1 < format.Length && format[i + 1] == '}')
            {
                text.Append('}');
                i += 2;
                continue;
            }

            if (c == '{')
            {
                var close = format.IndexOf('}', i);
                if (close > i
                    && int.TryParse(format.AsSpan(i + 1, close - i - 1), out var index)
                    && index >= 0 && index < step.Labels.Count)
                {
                    if (text.Length > 0) runs.Add(new HelpRun(text.ToString(), false));
                    text.Clear();
                    runs.Add(new HelpRun(step.Labels[index](), true));
                    i = close + 1;
                    continue;
                }

                AppLog.Warn("Help", $"step placeholder doesn't match its labels: {format}");
            }

            text.Append(c);
            i++;
        }

        if (text.Length > 0) runs.Add(new HelpRun(text.ToString(), false));
        return runs;
    }

    public static string Plain(HelpStep step) => string.Concat(Runs(step).Select(r => r.Text));
}
