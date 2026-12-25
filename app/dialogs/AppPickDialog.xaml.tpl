<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Tag="wide" RowSpacing="10">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <Grid ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <TextBlock Text="{Binding Hint}" Style="{StaticResource Muted}" TextWrapping="Wrap" VerticalAlignment="Center"/>
      <Button Grid.Column="1" Content="Выбрать файл .exe" Command="{Binding BrowseCmd}" VerticalAlignment="Center"/></Grid>
    <Border Grid.Row="1" Style="{StaticResource Card}" Padding="0"><Grid>
      <ListView ItemsSource="{Binding Items}" SelectedItem="{Binding Selected, Mode=TwoWay}" SelectionMode="Single">
        <ListView.ItemContainerStyle><Style TargetType="ListViewItem"><Setter Property="MinHeight" Value="0"/><Setter Property="Padding" Value="8,0"/><Setter Property="Margin" Value="0"/><Setter Property="HorizontalContentAlignment" Value="Stretch"/></Style></ListView.ItemContainerStyle>
        <ListView.ItemTemplate><DataTemplate>
          <Grid Height="40"><Border CornerRadius="6" Margin="0,2" Background="#1E808080" IsHitTestVisible="False"/>
            <Grid Margin="12,0" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
              <TextBlock Text="{Binding Title}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="{Binding Exe}" Style="{StaticResource Muted}" VerticalAlignment="Center"/></Grid></Grid>
        </DataTemplate></ListView.ItemTemplate>
      </ListView>
      <TextBlock Text="Ищу запущенные программы…" Style="{StaticResource Muted}" HorizontalAlignment="Center" VerticalAlignment="Center" Visibility="{Vis IsEmpty}"/>
    </Grid></Border>
  </Grid>
</UserControl>
