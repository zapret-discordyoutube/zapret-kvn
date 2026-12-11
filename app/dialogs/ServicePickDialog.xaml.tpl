<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Tag="wide" RowSpacing="6">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <TextBlock Text="{Binding Hint}" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
    <Grid Grid.Row="1" Margin="16,10,16,0" ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="40"/><ColumnDefinition Width="*" MinWidth="200"/><ColumnDefinition Width="150"/><ColumnDefinition Width="90"/><ColumnDefinition Width="110"/><ColumnDefinition Width="110"/></Grid.ColumnDefinitions>
      <Icon Glyph="E774" Size="12" Opacity="0.7" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="Сервер" Style="{StaticResource Muted}" FontWeight="SemiBold"/><TextBlock Grid.Column="2" Text="Протокол" Style="{StaticResource Muted}" FontWeight="SemiBold"/><TextBlock Grid.Column="3" Text="Ядро" Style="{StaticResource Muted}" FontWeight="SemiBold"/>
      <TextBlock Grid.Column="4" Text="Пинг" Style="{StaticResource Muted}" FontWeight="SemiBold" HorizontalAlignment="Right"/><TextBlock Grid.Column="5" Text="Скорость" Style="{StaticResource Muted}" FontWeight="SemiBold" HorizontalAlignment="Right"/>
    </Grid>
    <Border Grid.Row="2" Style="{StaticResource Card}" Padding="0">
      <Grid>
        <ListView ItemsSource="{Binding Items}" SelectedItem="{Binding Selected, Mode=TwoWay}" SelectionMode="Single">
          <ListView.ItemContainerStyle><Style TargetType="ListViewItem"><Setter Property="MinHeight" Value="0"/><Setter Property="Padding" Value="8,0"/><Setter Property="Margin" Value="0"/><Setter Property="HorizontalContentAlignment" Value="Stretch"/></Style></ListView.ItemContainerStyle>
          <ListView.ItemTemplate><DataTemplate>
            <Grid Height="40">
              <Border CornerRadius="6" Margin="0,2" Background="#1E808080" IsHitTestVisible="False"/>
              <Grid Margin="8,0" ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="40"/><ColumnDefinition Width="*" MinWidth="200"/><ColumnDefinition Width="150"/><ColumnDefinition Width="90"/><ColumnDefinition Width="110"/><ColumnDefinition Width="110"/></Grid.ColumnDefinitions>
                <Grid VerticalAlignment="Center" HorizontalAlignment="Left"><Border Width="26" Height="18" CornerRadius="3" Background="#22808080"><TextBlock Text="{Binding Country}" Style="{StaticResource Muted}" FontSize="10" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><Border Width="26" Height="18" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080"><Image Source="{Brush FlagImage Country}" Stretch="UniformToFill"/></Border></Grid>
                <StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center" Spacing="8"><Ellipse Width="8" Height="8" Fill="#2EC27E" Visibility="{Vis IsMain}" VerticalAlignment="Center" ToolTipService.ToolTip="Ваш основной сервер сейчас"/><TextBlock Text="{Binding Name}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/><Border Style="{StaticResource Pill}" Visibility="{Vis IsPinned}" VerticalAlignment="Center"><TextBlock Text="закреплён" Style="{StaticResource Muted}"/></Border></StackPanel>
                <Border Grid.Column="2" Style="{StaticResource Pill}" VerticalAlignment="Center" HorizontalAlignment="Left"><TextBlock Text="{Binding Proto}" TextTrimming="CharacterEllipsis" Style="{StaticResource Muted}"/></Border>
                <TextBlock Grid.Column="3" Text="{Binding Core}" Style="{StaticResource Muted}" FontSize="13" VerticalAlignment="Center"/>
                <StackPanel Grid.Column="4" Orientation="Horizontal" HorizontalAlignment="Right" VerticalAlignment="Center"><Ellipse Width="8" Height="8" Fill="{Brush PingBrush PingKind}" Margin="0,0,8,0" Visibility="{Vis HasPing}"/><TextBlock Text="{Binding PingText}" FontWeight="SemiBold" Foreground="{Brush PingBrush PingKind}"/></StackPanel>
                <TextBlock Grid.Column="5" Text="{Binding SpeedText}" FontWeight="SemiBold" Foreground="{Brush PingBrush SpeedKind}" HorizontalAlignment="Right" VerticalAlignment="Center"/>
              </Grid>
            </Grid>
          </DataTemplate></ListView.ItemTemplate>
        </ListView>
        <StackPanel Visibility="{Vis IsEmpty}" HorizontalAlignment="Center" VerticalAlignment="Center" Spacing="6"><FontIcon Glyph="&#xE774;" FontSize="28" Opacity="0.5"/><TextBlock Text="Подходящих серверов нет" FontWeight="SemiBold" HorizontalAlignment="Center"/><TextBlock Text="Подписка ещё не загрузилась или в ней нет серверов с нужным ядром. Откройте «Серверы → Подписки»." Style="{StaticResource Muted}" TextWrapping="Wrap" TextAlignment="Center" MaxWidth="420"/></StackPanel>
      </Grid>
    </Border>
  </Grid>
</UserControl>
