<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer Tag="wide" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled">
    <StackPanel Spacing="14" Margin="0,0,0,8">
      <Border Style="{StaticResource Card}" Padding="24,20">
        <StackPanel Spacing="10">
          <StackPanel Orientation="Horizontal" Spacing="12"><ProgressRing IsActive="{Binding Busy}" Width="22" Height="22" Visibility="{Vis Busy}"/><TextBlock Text="{Binding Status}" FontSize="18" FontWeight="SemiBold" VerticalAlignment="Center"/></StackPanel>
          <TextBlock Text="Проверка идёт прямо с этого компьютера, тихо: один адрес один раз, в случайном порядке, не больше трёх сразу, с паузами. Сервер, измеренный меньше часа назад, не проверяется заново. Подключаться к серверу вы будете сами, нажатием на строку." Style="{StaticResource Muted}" TextWrapping="Wrap"/>
          <TextBlock Text="{Binding Note}" Visibility="{Vis HasNote}" TextWrapping="Wrap"/>
          <Button Content="Остановить поиск" Command="{Binding StopCmd}" Visibility="{Vis Busy}" HorizontalAlignment="Left" Padding="16,6"/>
        </StackPanel>
      </Border>
      <ItemsControl ItemsSource="{Binding Items}">
        <ItemsControl.ItemTemplate><DataTemplate>
          <Border Style="{StaticResource Card}" Padding="20,16" Margin="0,0,0,8">
            <Grid ColumnSpacing="18"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="110"/><ColumnDefinition Width="110"/><ColumnDefinition Width="150"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
              <Border Width="44" Height="30" CornerRadius="6" Background="#22808080" VerticalAlignment="Center"><Image Source="{Brush FlagImage Country}" Stretch="UniformToFill"/></Border>
              <StackPanel Grid.Column="1" VerticalAlignment="Center" Spacing="2"><TextBlock Text="{Binding Name}" FontSize="15" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/><TextBlock Text="{Binding Proto}" Style="{StaticResource Muted}"/></StackPanel>
              <StackPanel Grid.Column="2" VerticalAlignment="Center"><TextBlock Text="{Binding PingText}" FontSize="18" FontWeight="SemiBold"/><TextBlock Text="пинг" Style="{StaticResource Muted}"/></StackPanel>
              <StackPanel Grid.Column="3" VerticalAlignment="Center"><TextBlock Text="{Binding SpeedText}" FontSize="18" FontWeight="SemiBold"/><TextBlock Text="скорость" Style="{StaticResource Muted}"/></StackPanel>
              <StackPanel Grid.Column="4" VerticalAlignment="Center"><TextBlock Text="{Binding StabilityText}" FontSize="16" FontWeight="SemiBold" Foreground="{Brush PingBrush StabilityKind}"/><TextBlock Text="{Binding StabilityHint}" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel>
              <Button Grid.Column="5" Content="Подключиться" Command="{Binding ConnectCmd}" Style="{StaticResource PrimaryButton}" Padding="16,6" VerticalAlignment="Center"/>
            </Grid>
          </Border>
        </DataTemplate></ItemsControl.ItemTemplate>
      </ItemsControl>
    </StackPanel>
  </ScrollViewer>
</UserControl>
