<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Tag="wide" RowSpacing="6">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <TextBlock Text="{Binding Hint}" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
    <Grid Grid.Row="1" Margin="14,10,14,0" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="180"/><ColumnDefinition Width="140"/><ColumnDefinition Width="100"/><ColumnDefinition Width="110"/></Grid.ColumnDefinitions>
      <TextBlock Text="Сервер" Style="{StaticResource Muted}" FontWeight="SemiBold"/><TextBlock Grid.Column="1" Text="Группа" Style="{StaticResource Muted}" FontWeight="SemiBold"/><TextBlock Grid.Column="2" Text="Протокол" Style="{StaticResource Muted}" FontWeight="SemiBold"/>
      <TextBlock Grid.Column="3" Text="Пинг" Style="{StaticResource Muted}" FontWeight="SemiBold" HorizontalAlignment="Right"/><TextBlock Grid.Column="4" Text="Скорость" Style="{StaticResource Muted}" FontWeight="SemiBold" HorizontalAlignment="Right"/>
    </Grid>
    <Border Grid.Row="2" Style="{StaticResource Card}" Padding="0">
      <Grid>
        <ListView ItemsSource="{Binding Items}" SelectedItem="{Binding Selected, Mode=TwoWay}" SelectionMode="Single">
          <ListView.ItemContainerStyle><Style TargetType="ListViewItem"><Setter Property="MinHeight" Value="0"/><Setter Property="Padding" Value="14,0"/><Setter Property="Margin" Value="2,1"/><Setter Property="HorizontalContentAlignment" Value="Stretch"/></Style></ListView.ItemContainerStyle>
          <ListView.ItemTemplate><DataTemplate>
            <Grid Height="38" ColumnSpacing="16">
              <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="180"/><ColumnDefinition Width="140"/><ColumnDefinition Width="100"/><ColumnDefinition Width="110"/></Grid.ColumnDefinitions>
              <TextBlock Text="{Binding Name}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
              <TextBlock Grid.Column="1" Text="{Binding Group}" Style="{StaticResource Muted}" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
              <TextBlock Grid.Column="2" Text="{Binding Proto}" Style="{StaticResource Muted}" VerticalAlignment="Center"/>
              <TextBlock Grid.Column="3" Text="{Binding PingText}" HorizontalAlignment="Right" VerticalAlignment="Center"/>
              <TextBlock Grid.Column="4" Text="{Binding SpeedText}" HorizontalAlignment="Right" VerticalAlignment="Center" FontWeight="SemiBold"/>
            </Grid>
          </DataTemplate></ListView.ItemTemplate>
        </ListView>
        <StackPanel Visibility="{Vis IsEmpty}" HorizontalAlignment="Center" VerticalAlignment="Center" Spacing="6"><FontIcon Glyph="&#xE774;" FontSize="28" Opacity="0.5"/><TextBlock Text="Подходящих серверов нет" FontWeight="SemiBold" HorizontalAlignment="Center"/><TextBlock Text="Подписка ещё не загрузилась или в ней нет серверов с нужным ядром. Откройте «Серверы → Подписки»." Style="{StaticResource Muted}" TextWrapping="Wrap" TextAlignment="Center" MaxWidth="420"/></StackPanel>
      </Grid>
    </Border>
  </Grid>
</UserControl>
