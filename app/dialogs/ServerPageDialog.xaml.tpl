<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer Tag="wide" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled">
    <StackPanel Spacing="16" Margin="0,0,0,8">
      <Border Style="{StaticResource Card}" Padding="28,24">
        <Grid RowSpacing="22">
          <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
          <Grid ColumnSpacing="24"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="170"/></Grid.ColumnDefinitions>
            <Border Width="92" Height="64" CornerRadius="10" VerticalAlignment="Top" Background="#22808080"><Image Source="{Brush FlagImage Server.Country}" Stretch="UniformToFill"/></Border>
            <StackPanel Grid.Column="1" Spacing="6" VerticalAlignment="Center">
              <TextBlock Text="{Binding Server.Name}" FontSize="26" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/>
              <TextBlock Text="{Binding Subtitle}" Style="{StaticResource Muted}" TextTrimming="CharacterEllipsis"/>
              <StackPanel Orientation="Horizontal" Spacing="8" Margin="0,4,0,0">
                <Border Style="{StaticResource Pill}"><TextBlock Text="{Binding Server.Proto}"/></Border>
                <Border Style="{StaticResource Pill}"><StackPanel Orientation="Horizontal" Spacing="6"><Icon Glyph="E774" Size="11"/><TextBlock Text="{Binding Server.Core}"/></StackPanel></Border>
                <Border Style="{StaticResource Pill}" Visibility="{Vis Server.IsCurrent}" Background="#332EC27E"><TextBlock Text="Подключено сейчас" Foreground="#2EC27E"/></Border>
              </StackPanel>
            </StackPanel>
            <StackPanel Grid.Column="2" HorizontalAlignment="Right" Spacing="2"><TextBlock Text="Задержка" Style="{StaticResource Muted}" HorizontalAlignment="Right"/><TextBlock Text="{Binding Server.PingDetail}" FontSize="30" FontWeight="SemiBold" Foreground="{Brush PingBrush Server.PingKind}" HorizontalAlignment="Right"/><TextBlock Text="{Binding Server.SpeedText}" Style="{StaticResource Muted}" HorizontalAlignment="Right"/></StackPanel>
          </Grid>
          <StackPanel Grid.Row="1" Orientation="Horizontal" Spacing="10">
            <Button Style="{StaticResource PrimaryButton}" Command="{Binding ConnectCmd}" MinWidth="180" Padding="22,9"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E7E8" Size="14"/><TextBlock Text="{Binding ConnectText}"/></StackPanel></Button>
            <Button Command="{Binding PingCmd}" Padding="18,9"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E9D9" Size="14"/><TextBlock Text="Проверить пинг"/></StackPanel></Button>
            <Button Command="{Binding FavoriteCmd}" Padding="18,9" MinWidth="190"><StackPanel Orientation="Horizontal" Spacing="8"><FontIcon Glyph="{Binding FavoriteGlyph}" FontSize="14" Foreground="#F5A623"/><TextBlock Text="{Binding FavoriteText}"/></StackPanel></Button>
            <Button Command="{Binding CopyCmd}" Padding="18,9"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E8C8" Size="14"/><TextBlock Text="Копировать ссылку"/></StackPanel></Button>
            <Button Command="{Binding DeleteCmd}" Padding="18,9"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E74D" Size="14" Foreground="#E5484D"/><TextBlock Text="Удалить"/></StackPanel></Button>
          </StackPanel>
        </Grid>
      </Border>
      <Grid ColumnSpacing="16">
        <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Border Style="{StaticResource Card}" Padding="24,20" VerticalAlignment="Stretch">
          <StackPanel Spacing="12"><StackPanel Orientation="Horizontal" Spacing="10"><Icon Glyph="E968" Size="16"/><TextBlock Text="Подключение" FontSize="16" FontWeight="SemiBold"/></StackPanel>
            <ItemsControl ItemsSource="{Binding ConnectionRows}"><ItemsControl.ItemTemplate><DataTemplate><Grid Margin="0,5" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="200"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><TextBlock Text="{Binding Key}" Style="{StaticResource Muted}" TextWrapping="Wrap"/><TextBlock Grid.Column="1" Text="{Binding Value}" IsTextSelectionEnabled="True" TextWrapping="Wrap"/></Grid></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
          </StackPanel>
        </Border>
        <Border Grid.Column="1" Style="{StaticResource Card}" Padding="24,20" VerticalAlignment="Stretch">
          <StackPanel Spacing="12"><StackPanel Orientation="Horizontal" Spacing="10"><Icon Glyph="E774" Size="16"/><TextBlock Text="Протокол и ядро" FontSize="16" FontWeight="SemiBold"/></StackPanel>
            <ItemsControl ItemsSource="{Binding ProtocolRows}"><ItemsControl.ItemTemplate><DataTemplate><Grid Margin="0,5" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="200"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><TextBlock Text="{Binding Key}" Style="{StaticResource Muted}" TextWrapping="Wrap"/><TextBlock Grid.Column="1" Text="{Binding Value}" IsTextSelectionEnabled="True" TextWrapping="Wrap"/></Grid></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
          </StackPanel>
        </Border>
      </Grid>
      <Border Style="{StaticResource Card}" Padding="24,20">
        <StackPanel Spacing="12"><StackPanel Orientation="Horizontal" Spacing="10"><Icon Glyph="E946" Size="16"/><TextBlock Text="Источник" FontSize="16" FontWeight="SemiBold"/></StackPanel>
          <ItemsControl ItemsSource="{Binding SourceRows}"><ItemsControl.ItemTemplate><DataTemplate><Grid Margin="0,5" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="200"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><TextBlock Text="{Binding Key}" Style="{StaticResource Muted}" TextWrapping="Wrap"/><TextBlock Grid.Column="1" Text="{Binding Value}" IsTextSelectionEnabled="True" TextWrapping="Wrap"/></Grid></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
        </StackPanel>
      </Border>
    </StackPanel>
  </ScrollViewer>
</UserControl>
