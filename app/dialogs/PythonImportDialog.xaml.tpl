<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer Tag="wide" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled">
    <StackPanel Spacing="14" Margin="0,0,0,8">
      <Border Style="{StaticResource Card}" Padding="24,20">
        <StackPanel Spacing="12">
          <TextBlock Text="Перенос из прежнего приложения" FontSize="18" FontWeight="SemiBold"/>
          <TextBlock Text="Подписки, серверы, избранное и основные настройки старого Zapret KVN переходят сюда. Из старого приложения ничего не удаляется, перенос можно повторить: он заменяет только то, что принёс раньше, и не трогает добавленное вами потом." TextWrapping="Wrap" Style="{StaticResource Muted}"/>
          <ItemsControl ItemsSource="{Binding Found}" Visibility="{Vis HasFound}">
            <ItemsControl.ItemTemplate><DataTemplate>
              <Button Command="{Binding DataContext.UseFoundCmd, ElementName=PathBox}" CommandParameter="{Binding}" Style="{StaticResource GhostButton}" HorizontalAlignment="Stretch" HorizontalContentAlignment="Left" Padding="12,8" Margin="0,0,0,4"><StackPanel Orientation="Horizontal" Spacing="10"><Icon Glyph="E8B7" Size="14"/><TextBlock Text="{Binding}" TextTrimming="CharacterEllipsis"/></StackPanel></Button>
            </DataTemplate></ItemsControl.ItemTemplate>
          </ItemsControl>
          <Grid ColumnSpacing="8"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <TextBox x:Name="PathBox" Text="{Txt Path}" Hint="Путь к файлу data\state.enc прежнего приложения"/>
            <Button Grid.Column="1" Content="Выбрать файл…" Command="{Binding PickCmd}" Padding="14,6"/>
          </Grid>
          <Grid ColumnSpacing="8" Visibility="{Vis NeedsPassword}"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <StackPanel Spacing="4"><TextBlock Text="Пароль данных прежнего приложения" Style="{StaticResource Muted}"/><PasswordBox x:Name="PassBox" Password="{Binding Password, Mode=TwoWay}"/></StackPanel>
            <Button Grid.Column="1" Content="Открыть" Command="{Binding ReadCmd}" Style="{StaticResource PrimaryButton}" Padding="14,6"/>
          </Grid>
          <Button Content="Прочитать файл" Command="{Binding ReadCmd}" HorizontalAlignment="Left" Padding="16,6"/>
        </StackPanel>
      </Border>
      <Border Style="{StaticResource Card}" Padding="24,18">
        <StackPanel Spacing="8"><TextBlock Text="{Binding Status}" TextWrapping="Wrap" FontSize="15" FontWeight="SemiBold"/>
          <ItemsControl ItemsSource="{Binding Summary}" Visibility="{Vis HasSummary}"><ItemsControl.ItemTemplate><DataTemplate>
            <Grid ColumnSpacing="24" Margin="0,2"><Grid.ColumnDefinitions><ColumnDefinition Width="240"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><TextBlock Text="{Binding Key}" Opacity="0.65" TextWrapping="Wrap"/><TextBlock Grid.Column="1" Text="{Binding Value}" TextWrapping="Wrap"/></Grid>
          </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
          <Button Content="Перенести" Command="{Binding ImportCmd}" Visibility="{Vis ShowImport}" Style="{StaticResource PrimaryButton}" HorizontalAlignment="Left" Padding="22,8" Margin="0,8,0,0"/>
        </StackPanel>
      </Border>
      <Border Style="{StaticResource Card}" Padding="24,18" Visibility="{Vis HasSkipped}">
        <StackPanel Spacing="8"><TextBlock Text="Что не переносится, и почему" FontSize="15" FontWeight="SemiBold"/>
          <ItemsControl ItemsSource="{Binding Skipped}"><ItemsControl.ItemTemplate><DataTemplate><TextBlock Text="{Binding}" TextWrapping="Wrap" Style="{StaticResource Muted}" Margin="0,2"/></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
        </StackPanel>
      </Border>
    </StackPanel>
  </ScrollViewer>
</UserControl>
