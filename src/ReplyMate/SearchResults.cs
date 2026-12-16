using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace ReplyMate;

// AlternationIndex is assigned to the realized container, not the item. Following
// that binding keeps numbering correct when rows are recycled while scrolling.
public sealed class SearchRowNumber : IValueConverter
{
    public object Convert(object value, Type type, object parameter, CultureInfo culture) =>
        value is int i && i >= 0 ? (i + 1).ToString(culture) + "." : "";
    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class MainWindow
{
    const int SearchPageSize = 10;
    List<Entry> searchMatches = new();
    bool showingAllMatches;
    internal bool ShowingResults => SearchResultsOverlay?.Visibility == Visibility.Visible;
    internal ListBox ActiveEntryList => ShowingResults ? SearchResultsList : EntryList;
    Canvas ActiveHoverLayer => ShowingResults ? SearchHoverLayer : HoverPreviewLayer;

    void SetupSearchResults(bool protectedGestures)
    {
        // Reuse the standard gestures, never dispatch through the selection under the overlay.
        SearchResultsList.ContextMenu = ThemedMenu();
        SearchResultsList.PreviewMouseRightButtonDown += (_, e) => SelectEntryMenuTarget(e.OriginalSource as DependencyObject);
        SearchResultsList.ContextMenuOpening += (_, _) => BuildEntryMenu();
        SearchResultsList.PreviewMouseLeftButtonDown += QuickSendArrow_Down;
        SearchResultsList.PreviewMouseLeftButtonUp += QuickSendArrow_Up;
        if (protectedGestures) SearchResultsList.PreviewMouseLeftButtonDown += QaEntryPreviewMouseDown;
        SearchResultsList.MouseLeave += (_, _) => StopHover();
        SearchResultsList.PreviewMouseDown += (_, _) => StopHover();
        SearchResultsList.PreviewMouseWheel += (_, _) => StopHover();
        SearchResultsList.PreviewMouseMove += (_, e) =>
            TrackHover(IsQuickSendArrow(e.OriginalSource) ? null : ItemAt(e.OriginalSource as DependencyObject) as Entry,
                e.GetPosition(SearchHoverLayer));
    }

    void RefreshSearchResults(bool changed)
    {
        if (!ready) return;
        StopHover();
        qaGesture.Reset();
        quickSend.Cancel();
        dragItem = null;
        if (showPreview) SetPreviewVisible(false);
        if (string.IsNullOrWhiteSpace(SearchBox.Text) || BottomSearch.Visibility != Visibility.Visible)
        {
            SearchResultsOverlay.Visibility = Visibility.Collapsed;
            SearchResultsList.ItemsSource = null;
            searchMatches.Clear();
            showingAllMatches = false;
            return;
        }
        CloseHistory();
        var type = (TypeFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        // The category and its expanded rows belong to the list underneath the search
        // sheet. Search the whole active group, keeping the recycle bin separate.
        var searchCategory = CurrentCategory == "trash" ? "trash" : "all";
        searchMatches = FilterScope(store.Query(searchCategory, type, SearchBox.Text)).ToList();
        SearchResultsOverlay.Visibility = Visibility.Visible;
        DisplayMatches(!changed && showingAllMatches, changed ? null : (SearchResultsList.SelectedItem as Entry)?.Id);
    }

    void DisplayMatches(bool all, string? keepId)
    {
        showingAllMatches = all && searchMatches.Count > SearchPageSize;
        var visible = showingAllMatches ? searchMatches : searchMatches.Take(SearchPageSize).ToList();
        SearchResultsList.ItemsSource = visible;
        var selected = keepId == null ? null : visible.FirstOrDefault(e => e.Id == keepId);
        SearchResultsList.SelectedItem = selected;
        if (visible.Count != 0) SearchResultsList.ScrollIntoView(selected ?? visible[0]);
        SearchEmpty.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowAllSearchResults.Visibility = searchMatches.Count > SearchPageSize ? Visibility.Visible : Visibility.Collapsed;
        ShowAllSearchResults.Content = showingAllMatches ? "仅显示前 10 条" : $"显示全部（{searchMatches.Count}）";
    }

    void ShowAllSearchResults_Click(object sender, RoutedEventArgs e)
    {
        StopHover();
        RememberCurrentSearch();
        DisplayMatches(!showingAllMatches,(SearchResultsList.SelectedItem as Entry)?.Id);
    }

    void SearchBackdrop_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        RememberCurrentSearch();
        SearchBox.Clear();
    }
}
