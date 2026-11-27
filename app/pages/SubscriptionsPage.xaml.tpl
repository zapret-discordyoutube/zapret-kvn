<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <PageHeader Title="Подписки" Sub="Источники серверов, обновление и срок действия">
      <Button Content="Обновить все" Command="{Binding UpdateAllCmd}" IsEnabled="{Binding SubIdle}" Margin="0,0,8,0" Padding="14,6"/>
      <Button Style="{StaticResource PrimaryButton}" Command="{Binding AddSubCmd}" Padding="16,6" Margin="0,0,8,0"><StackPanel Orientation="Horizontal"><Icon Glyph="E710" Size="13" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="Добавить"/></StackPanel></Button>
      <Button x:Name="MoreBtn" Style="{StaticResource GhostButton}"><Icon Glyph="E712" Size="16"/></Button>
    </PageHeader>
    <ListView Grid.Row="1" ItemsSource="{Binding Subs}" SelectedItem="{Binding SelectedSub, Mode=TwoWay}" SelectionMode="Single">
      <ListView.ItemTemplate><DataTemplate>
        <Grid Height="84" MinWidth="700"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="150"/><ColumnDefinition Width="150"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
          <StackPanel VerticalAlignment="Center"><TextBlock Text="{Binding Name}" FontSize="16" FontWeight="SemiBold"/><TextBlock Text="{Binding Url}" Style="{StaticResource Mono}" Opacity="0.6" Margin="0,2,0,0"/>
            <StackPanel Orientation="Horizontal" Margin="0,4,0,0"><Border Style="{StaticResource Pill}"><TextBlock Text="{Binding Status}" Style="{StaticResource Muted}"/></Border><TextBlock Text="{Binding Updated}" Style="{StaticResource Muted}" Margin="10,0,0,0" VerticalAlignment="Center"/></StackPanel></StackPanel>
          <StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding Nodes}" FontSize="20" FontWeight="SemiBold"/><TextBlock Text="серверов" Style="{StaticResource Muted}"/></StackPanel>
          <StackPanel Grid.Column="2" VerticalAlignment="Center"><TextBlock Text="{Binding Traffic}"/><TextBlock Text="{Binding Expires}" Style="{StaticResource Muted}"/></StackPanel>
          <StackPanel Grid.Column="3" VerticalAlignment="Center" Margin="0,0,8,0"><TextBlock Text="Автообновление" Style="{StaticResource Muted}" Margin="0,0,0,4"/><Toggle Bind="Auto"/></StackPanel>
        </Grid></DataTemplate></ListView.ItemTemplate>
    </ListView>
  </Grid>
</UserControl>
